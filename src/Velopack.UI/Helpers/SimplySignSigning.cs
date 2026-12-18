// <copyright file="SimplySignSigning.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.IO;
using System.Net.Mail;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace Velopack.UI.Helpers;

/// <summary>
/// Configures SafeSign and preserves existing Authenticode signatures during packaging.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal static class SimplySignSigning
{
    private static readonly SearchValues<char> WrapperSpecialCharacters = SearchValues.Create("\"%!^&|<>\r\n");
    private static readonly SearchValues<char> TemplateSpecialCharacters = SearchValues.Create("%!\r\n");
    private static readonly Regex EnvironmentNamePattern = new("^[A-Z][A-Z0-9_]*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private const string ExecutableVariable = "VELOPACK_UI_SAFESIGN_EXECUTABLE";
    private const string ProviderVariable = "VELOPACK_UI_SAFESIGN_PROVIDER";
    private const string TimestampVariable = "VELOPACK_UI_SAFESIGN_TIMESTAMP";
    private const string HashVariable = "VELOPACK_UI_SAFESIGN_HASH";
    private const string TimestampHashVariable = "VELOPACK_UI_SAFESIGN_TIMESTAMP_HASH";
    private const string DescriptionVariable = "VELOPACK_UI_SAFESIGN_DESCRIPTION";
    private const string DescriptionUrlVariable = "VELOPACK_UI_SAFESIGN_DESCRIPTION_URL";
    private const string SkipPackageContentsVariable = "VELOPACK_UI_SAFESIGN_SKIP_PACKAGE_CONTENTS";
    private const string FileVariable = "VELOPACK_UI_SAFESIGN_FILE";
    private static readonly string[] EnvironmentPrefixes = ["CERTUM_", "SAFESIGN_", "AWS_", "AZURE_", "GOOGLE_", "VAULT_", "OCI_", "DIGICERT_", "SSLCOM_", "CSC_", "SIGNSERVER_", "FORTANIX_", "CODESIGNSECURE_", "GARASIGN_", "SIGNPATH_", "VENAFI_"];
    private static readonly string[] ExtraPayloadExtensions = [".efi", ".sys", ".ocx", ".scr", ".cpl", ".msi", ".msp", ".mst", ".cab", ".cat", ".ps1", ".psm1", ".psd1", ".ps1xml", ".cdxml", ".psc1", ".vbs", ".vbe", ".js", ".wsf"];

    /// <summary>Gets the SafeSign provider catalog.</summary>
    internal static IReadOnlyList<string> Providers { get; } = Array.AsReadOnly<string>(["certum", "file", "store", "aws-kms", "azure-artifact-signing", "azure-key-vault", "google-cloud-kms", "hashicorp-vault", "oracle-kms", "digicert-keylocker", "sslcom-esigner", "csc", "keyfactor-signserver", "fortanix-dsm", "encryption-consulting", "garasign", "signpath", "venafi-codesign"]);

    /// <summary>Gets the digest algorithms supported by SafeSign.</summary>
    internal static IReadOnlyList<string> Hashes { get; } = Array.AsReadOnly<string>(["SHA256", "SHA384", "SHA512"]);

    /// <summary>Returns a configuration error or null when SafeSign is ready.</summary>
    /// <param name="model">The signing settings.</param>
    /// <returns>The configuration error, if any.</returns>
    internal static string? GetValidationError(VelopackModel model)
    {
        var executable = model.SimplySignExecutablePath;
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) ||
            !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
        {
            return "Select an installed safesign.exe using its full path.";
        }

        if (!ContainsProvider(model.SafeSignProvider))
        {
            return "Select a supported SafeSign provider.";
        }

        if (!IsSupportedHash(model.SafeSignHash) || !IsSupportedHash(model.SafeSignTimestampHash))
        {
            return "Select SHA256, SHA384, or SHA512 for SafeSign hashes.";
        }

        if (!string.IsNullOrWhiteSpace(model.SafeSignDescriptionUrl) &&
            (!Uri.TryCreate(model.SafeSignDescriptionUrl, UriKind.Absolute, out var descriptionUrl) ||
             (descriptionUrl.Scheme != Uri.UriSchemeHttp && descriptionUrl.Scheme != Uri.UriSchemeHttps) || !string.IsNullOrEmpty(descriptionUrl.UserInfo)))
        {
            return "Enter a valid HTTP or HTTPS signature description URL without credentials.";
        }

        if (!string.IsNullOrWhiteSpace(model.SignParams) || !string.IsNullOrWhiteSpace(model.SignTemplate) || !string.IsNullOrWhiteSpace(model.AzureTrustedSignFile))
        {
            return "Clear Sign Params, Sign Template and Azure Trusted Sign File when using SafeSign.";
        }

        if (!string.IsNullOrWhiteSpace(model.SafeSignTimestampUrl) && (!Uri.TryCreate(model.SafeSignTimestampUrl, UriKind.Absolute, out var timestamp) ||
            (timestamp.Scheme != Uri.UriSchemeHttp && timestamp.Scheme != Uri.UriSchemeHttps) || !string.IsNullOrEmpty(timestamp.UserInfo)))
        {
            return "Enter an HTTP or HTTPS timestamp URL without credentials.";
        }

        if (ParseEnvironment(model.SafeSignEnvironment, out _) is { } environmentError)
        {
            return environmentError;
        }

        if (model.SafeSignProvider != "certum")
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(model.SimplySignEmail) && (!MailAddress.TryCreate(model.SimplySignEmail, out var address) ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(address.Address), Encoding.UTF8.GetBytes(model.SimplySignEmail))))
        {
            return "Enter a valid Certum SimplySign email address, or supply it through the environment.";
        }

        return !string.IsNullOrWhiteSpace(model.SimplySignToken) &&
                (model.SimplySignToken.Length != 6 || model.SimplySignToken.AsSpan().ContainsAnyExceptInRange('0', '9'))
            ? "The SimplySign authenticator code must contain exactly six digits." : null;
    }

    /// <summary>Sets credentials on the packaging process and returns its signing template.</summary>
    /// <param name="startInfo">The packaging process configuration.</param>
    /// <param name="model">The signing settings.</param>
    /// <returns>The custom signing template.</returns>
    internal static string Configure(ProcessStartInfo startInfo, VelopackModel model)
    {
        var wrapper = Path.ChangeExtension(typeof(App).Assembly.Location, ".exe");
        if (string.IsNullOrWhiteSpace(wrapper))
        {
            wrapper = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the SafeSign packaging helper.");
        }

        if (wrapper.AsSpan().IndexOfAny(WrapperSpecialCharacters) >= 0)
        {
            throw new InvalidOperationException("The application path cannot contain command interpreter special characters when signing.");
        }

        ConfigureEnvironment(startInfo, model);

        // The wrapper uses ArgumentList to launch SafeSign. Provider credentials stay in the child environment.
        return $"\"{wrapper}\" --safesign-file {{{{file}}}}";
    }

    /// <summary>Configures private SafeSign options for packaging or standalone signing.</summary>
    internal static void ConfigureEnvironment(ProcessStartInfo startInfo, VelopackModel model)
    {
        if (GetValidationError(model) is { } error)
        {
            throw new InvalidOperationException(error);
        }

        _ = ParseEnvironment(model.SafeSignEnvironment, out var environment);
        foreach (var pair in environment)
        {
            startInfo.Environment[pair.Key] = pair.Value;
        }

        ApplyEnvironmentAliases(startInfo, model.SafeSignProvider, environment);

        startInfo.Environment[ExecutableVariable] = model.SimplySignExecutablePath;
        startInfo.Environment[ProviderVariable] = model.SafeSignProvider;
        startInfo.Environment[TimestampVariable] = model.SafeSignTimestampUrl ?? string.Empty;
        startInfo.Environment[HashVariable] = model.SafeSignHash;
        startInfo.Environment[TimestampHashVariable] = model.SafeSignTimestampHash;
        startInfo.Environment[DescriptionVariable] = model.SafeSignDescription ?? string.Empty;
        startInfo.Environment[DescriptionUrlVariable] = model.SafeSignDescriptionUrl ?? string.Empty;
        startInfo.Environment[SkipPackageContentsVariable] = model.SafeSignSkipPackageContents ? "1" : "0";
        if (model.SafeSignProvider != "certum")
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(model.SimplySignEmail))
        {
            startInfo.Environment["CERTUM_SIMPLYSIGN_EMAIL"] = model.SimplySignEmail;
        }

        if (string.IsNullOrWhiteSpace(model.SimplySignToken))
        {
            return;
        }

        foreach (var name in new[] { "CERTUM_SIMPLYSIGN_TOTP_SECRET", "CERTUM_OTP_URI", "CERTUM_TOTP_SECRET", "CERTUM_SIMPLYSIGN_REFRESH_TOKEN", "CERTUM_SIMPLYSIGN_ACCESS_TOKEN" })
        {
            startInfo.Environment.Remove(name);
        }

        startInfo.Environment["CERTUM_SIMPLYSIGN_OTP"] = model.SimplySignToken;
    }

    /// <summary>Signs payload formats that Velopack's PE-only payload scan does not visit.</summary>
    /// <param name="packDirectory">The application staging directory.</param>
    /// <param name="model">The signing settings.</param>
    /// <param name="packStartInfo">The configured packaging environment.</param>
    /// <param name="cancellationToken">Cancels signing and terminates signing processes.</param>
    /// <returns>A task representing signing the additional payload files.</returns>
    internal static async Task SignAdditionalPayloadAsync(string packDirectory, VelopackModel model, ProcessStartInfo packStartInfo, CancellationToken cancellationToken = default)
    {
        ValidateTemplatePath(packDirectory);
        ValidateTemplatePath(model.VelopackOutputPath ?? string.Empty);
        var exclude = string.IsNullOrWhiteSpace(model.SignExclude) ? null : TimedRegex.Create(model.SignExclude, RegexOptions.None, TimeSpan.FromSeconds(2));
        foreach (var file in Directory.EnumerateFiles(packDirectory, "*", SearchOption.AllDirectories))
        {
            var extension = Path.GetExtension(file);
            if (string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) || string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase))
            {
                ValidateTemplatePath(file);
            }

            if ((SafeSignPackages.IsPackage(file) || Array.Exists(ExtraPayloadExtensions, candidate => string.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase))) &&
                !(exclude?.IsMatch(file) ?? false))
            {
                await SignFileAsync(file, packStartInfo, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Rejects shell expansion in paths substituted by Velopack's Windows signing template.</summary>
    /// <param name="path">The staging, output, or payload path.</param>
    internal static void ValidateTemplatePath(string path)
    {
        if (path.AsSpan().IndexOfAny(TemplateSpecialCharacters) < 0)
        {
            return;
        }

        throw new InvalidOperationException("SafeSign packaging paths and payload names cannot contain %, !, or line breaks because Velopack expands its signing template through cmd.exe. Choose another output folder or rename the payload.");
    }

    /// <summary>Signs an unsigned file and refuses to overwrite damaged existing signatures.</summary>
    /// <param name="file">The payload or installer path.</param>
    /// <param name="environment">The private signing environment.</param>
    /// <param name="cancellationToken">Cancels signing and terminates signing processes.</param>
    /// <returns>A task representing signing.</returns>
    internal static Task SignFileAsync(string file, ProcessStartInfo environment, CancellationToken cancellationToken = default) =>
        SignAsync(file, file, environment, overwrite: true, cancellationToken);

    /// <summary>Creates a signed copy without modifying the input or overwriting an existing destination.</summary>
    internal static Task SignCopyAsync(string file, string destination, ProcessStartInfo environment, CancellationToken cancellationToken = default) =>
        SignAsync(file, destination, environment, overwrite: false, cancellationToken);

    private static async Task SignAsync(string file, string destination, ProcessStartInfo environment, bool overwrite, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        file = Path.GetFullPath(file);
        destination = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(file), Path.GetExtension(destination), StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The signed copy must use the same file extension as the source.");
        }

        if (!overwrite && File.Exists(destination))
        {
            throw new IOException("Choose a new file name for the signed copy.");
        }

        var isPackage = SafeSignPackages.IsPackage(file);
        var alreadySigned = isPackage
            ? SafeSignPackages.PreserveExistingSignature(file)
            : (await InspectAuthenticodeAsync(file, cancellationToken).ConfigureAwait(false)).Signed;
        if (alreadySigned && overwrite)
        {
            return;
        }

        var scratch = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(destination)!, ".velopack-sign-" + Path.GetRandomFileName()));
        try
        {
            var output = Path.Combine(scratch.FullName, Path.GetFileName(file));
            if (alreadySigned)
            {
                File.Copy(file, output);
            }
            else
            {
                await RunSignerAsync(file, output, environment, isPackage, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(output, destination, overwrite);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static async Task RunSignerAsync(string file, string output, ProcessStartInfo environment, bool isPackage, CancellationToken cancellationToken)
    {
        if (!environment.Environment.TryGetValue(ExecutableVariable, out var executable) || string.IsNullOrWhiteSpace(executable) ||
            !environment.Environment.TryGetValue(ProviderVariable, out var provider) || string.IsNullOrWhiteSpace(provider) || !ContainsProvider(provider))
        {
            throw new InvalidOperationException("The SafeSign child environment is missing or invalid. Start signing from Velopack.UI.");
        }

        ApplyEnvironmentAliases(environment, provider, null);
        var signer = CreateChildProcess(executable, environment);
        var hash = environment.Environment.TryGetValue(HashVariable, out var configuredHash) && configuredHash is not null && IsSupportedHash(configuredHash) ? configuredHash : "SHA256";
        foreach (var argument in new[] { "sign", file, "--output", output, "--provider", provider, "--hash", hash })
        {
            signer.ArgumentList.Add(argument);
        }

        var timestampRequested = environment.Environment.TryGetValue(TimestampVariable, out var timestamp) && !string.IsNullOrWhiteSpace(timestamp) &&
            !string.Equals(Path.GetExtension(file), ".rpm", StringComparison.OrdinalIgnoreCase);
        if (timestampRequested && timestamp is not null)
        {
            signer.ArgumentList.Add("--timestamp-url");
            signer.ArgumentList.Add(timestamp);
            if (environment.Environment.TryGetValue(TimestampHashVariable, out var timestampHash) && timestampHash is not null && IsSupportedHash(timestampHash))
            {
                signer.ArgumentList.Add("--timestamp-hash");
                signer.ArgumentList.Add(timestampHash);
            }
        }

        AddOptionalArgument(signer, environment, DescriptionVariable, "--description");
        AddOptionalArgument(signer, environment, DescriptionUrlVariable, "--description-url");

        if (environment.Environment.TryGetValue(SkipPackageContentsVariable, out var skipContents) && skipContents == "1" &&
            IsNuGetPackage(file))
        {
            signer.ArgumentList.Add("--skip-package-contents");
        }

        AddNonSecretProviderOptions(signer, provider);

        var (exitCode, _) = await RunAsync(signer, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            // Provider diagnostics can contain credentials. Do not copy them into the packaging log.
            throw new InvalidOperationException($"SafeSign failed for '{file}' (exit code {exitCode}). Check the selected provider's environment configuration.");
        }

        if (isPackage)
        {
            // SafeSign performs the format-specific signing checks and timestamping. Confirm the output carries the expected signature.
            if (SafeSignPackages.PreserveExistingSignature(output))
            {
                return;
            }
        }
        else
        {
            var (signed, timestamped) = await InspectAuthenticodeAsync(output, cancellationToken).ConfigureAwait(false);
            if (signed && (!timestampRequested || timestamped))
            {
                return;
            }
        }

        throw new InvalidOperationException($"SafeSign did not produce a verifiable signature and requested timestamp for '{file}'.");
    }

    private static bool IsNuGetPackage(string file) => Path.GetExtension(file).ToLowerInvariant() is ".nupkg" or ".snupkg";

    private static async Task<(bool Signed, bool Timestamped)> InspectAuthenticodeAsync(string file, CancellationToken cancellationToken)
    {
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var probe = CreateChildProcess(powershell, new ProcessStartInfo());
        probe.Environment[FileVariable] = file;
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference='Stop'; Import-Module (Join-Path $PSHOME 'Modules\\Microsoft.PowerShell.Security\\Microsoft.PowerShell.Security.psd1'); $s=Microsoft.PowerShell.Security\\Get-AuthenticodeSignature -LiteralPath $env:VELOPACK_UI_SAFESIGN_FILE; [Console]::Write($s.Status.ToString() + '|' + ($null -ne $s.TimeStamperCertificate).ToString())" })
        {
            probe.ArgumentList.Add(argument);
        }

        var (exitCode, status) = await RunInspectionAsync(probe, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"Could not inspect the signature of '{file}'. Signing was stopped.");
        }

        return (PreserveFileSignature(file, status), status.Trim().EndsWith("|True", StringComparison.Ordinal));
    }

    /// <summary>Applies the existing-signature policy to a Windows signature status.</summary>
    /// <param name="status">The Authenticode status.</param>
    /// <returns>Whether the existing signature should be preserved.</returns>
    internal static bool PreserveSignature(string status) => status switch
    {
        "Valid" or "NotTrusted" => true,
        "NotSigned" => false,
        _ => throw new InvalidOperationException($"The file has an invalid or unsupported Authenticode signature ({status}). Signing was stopped to preserve the original file."),
    };

    private static bool IsSupportedHash(string? hash) => hash is "SHA256" or "SHA384" or "SHA512";

    private static void AddOptionalArgument(ProcessStartInfo signer, ProcessStartInfo environment, string name, string option)
    {
        if (!environment.Environment.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        signer.ArgumentList.Add(option);
        signer.ArgumentList.Add(value);
    }

    private static bool ContainsProvider(string? provider)
    {
        foreach (var candidate in Providers)
        {
            if (string.Equals(candidate, provider, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool PreserveFileSignature(string file, string result)
    {
        var status = result.Trim().Split('|')[0];
        if (status != "UnknownError")
        {
            return PreserveSignature(status);
        }

        // PowerShell reports untrusted roots as UnknownError on some Windows versions.
        // Use the numeric trust result instead of matching localized error messages.
        var trust = NativeMethods.VerifyAuthenticode(file);
        return trust is 0 or 0x800B0109 or 0x800B010A or 0x800B0101
            ? true : throw new InvalidOperationException($"The file has an invalid Authenticode signature (0x{trust:X8}). Signing was stopped to preserve the original file.");
    }

    private static void ApplyEnvironmentAliases(ProcessStartInfo process, string provider, Dictionary<string, string>? session)
    {
        (string Source, string Target)[] aliases = provider switch
        {
            "file" => [("SAFESIGN_FILE_PATH", "SAFESIGN_CERT_FILE"), ("SAFESIGN_FILE_PASSWORD", "SAFESIGN_CERT_PASSWORD")],
            "store" => [("SAFESIGN_STORE_THUMBPRINT", "SAFESIGN_CERT_THUMBPRINT")],
            "azure-artifact-signing" => [("AZURE_CODESIGNING_ENDPOINT", "AZURE_ARTIFACT_SIGNING_ENDPOINT"), ("AZURE_CODESIGNING_ACCOUNT", "AZURE_ARTIFACT_SIGNING_ACCOUNT"), ("AZURE_CODESIGNING_PROFILE", "AZURE_ARTIFACT_SIGNING_PROFILE"), ("AZURE_CODESIGNING_ACCESS_TOKEN", "AZURE_ARTIFACT_SIGNING_ACCESS_TOKEN")],
            "google-cloud-kms" => [("GOOGLE_OAUTH_ACCESS_TOKEN", "GOOGLE_CLOUD_KMS_ACCESS_TOKEN")],
            "hashicorp-vault" => [("VAULT_TRANSIT_KEY", "SAFESIGN_VAULT_KEY"), ("VAULT_CERTIFICATE_PATH", "SAFESIGN_CERT_FILE")],
            "oracle-kms" => [("OCI_KMS_CERTIFICATE_PATH", "SAFESIGN_CERT_FILE"), ("OCI_TENANCY_OCID", "OCI_CLI_TENANCY"), ("OCI_USER_OCID", "OCI_CLI_USER"), ("OCI_FINGERPRINT", "OCI_CLI_FINGERPRINT"), ("OCI_PRIVATE_KEY_PATH", "OCI_CLI_KEY_FILE")],
            "keyfactor-signserver" => [("SIGNSERVER_ENDPOINT", "SAFESIGN_SIGNSERVER_URL"), ("SIGNSERVER_WORKER", "SAFESIGN_SIGNSERVER_WORKER"), ("SIGNSERVER_CERTIFICATE_PATH", "SAFESIGN_CERT_FILE"), ("SIGNSERVER_ACCESS_TOKEN", "SAFESIGN_SIGNSERVER_TOKEN")],
            "signpath" => [("SIGNPATH_SIGNING_POLICY_SLUG", "SIGNPATH_POLICY_SLUG"), ("SIGNPATH_CERTIFICATE_PATH", "SIGNPATH_CERT_FILE")],
            _ => [],
        };
        foreach (var (source, target) in aliases)
        {
            if (session?.TryGetValue(source, out var explicitValue) == true && !session.ContainsKey(target))
            {
                process.Environment[target] = explicitValue;
            }
            else if (!process.Environment.ContainsKey(target) && process.Environment.TryGetValue(source, out var value))
            {
                process.Environment[target] = value;
            }
        }
    }

    private static void AddNonSecretProviderOptions(ProcessStartInfo signer, string provider)
    {
        // SafeSign accepts these public identifiers as provider options.
        // Secrets are deliberately excluded: those continue through native environment fallbacks.
        (string Variable, string Option)[] options = provider switch
        {
            "aws-kms" => [("AWS_KMS_KEY_ID", "key-id"), ("AWS_KMS_CERTIFICATE_PATH", "cert-file")],
            "google-cloud-kms" => [("GOOGLE_KMS_KEY_VERSION", "key-version-name"), ("GOOGLE_KMS_CERTIFICATE_PATH", "cert-file"), ("GOOGLE_KMS_ENDPOINT", "endpoint")],
            "azure-key-vault" => [("AZURE_KEYVAULT_URL", "vault-uri"), ("AZURE_KEYVAULT_CERTIFICATE_NAME", "cert-name"), ("AZURE_KEYVAULT_CERTIFICATE_VERSION", "cert-version")],
            _ => [],
        };
        foreach (var (variable, option) in options)
        {
            if (signer.Environment.TryGetValue(variable, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                if (variable == "GOOGLE_KMS_ENDPOINT" &&
                    (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo)))
                {
                    throw new InvalidOperationException("The Google Cloud KMS endpoint must be an HTTPS URL without credentials.");
                }

                signer.ArgumentList.Add("--provider-option");
                signer.ArgumentList.Add(option + "=" + value);
            }
        }
    }

    private static async Task<(int ExitCode, string Output)> RunInspectionAsync(ProcessStartInfo probe, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            return await RunAsync(probe, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Windows signature inspection exceeded 30 seconds. Signing was stopped.");
        }
    }

    private static string? ParseEnvironment(string? text, out Dictionary<string, string> environment)
    {
        environment = new(StringComparer.OrdinalIgnoreCase);
        foreach (var line in (text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('=');
            var name = separator < 0 ? string.Empty : line[..separator].Trim();
            if (separator < 1 || !EnvironmentNamePattern.IsMatch(name) ||
                !Array.Exists(EnvironmentPrefixes, prefix => name.StartsWith(prefix, StringComparison.Ordinal)) || environment.ContainsKey(name) || line.Contains('\0'))
            {
                return "Enter one unique SafeSign provider environment variable per line as NAME=value (for example SAFESIGN_FILE_PASSWORD=...).";
            }

            environment.Add(name, line[(separator + 1)..]);
        }

        return null;
    }

    private static ProcessStartInfo CreateChildProcess(string executable, ProcessStartInfo environment)
    {
        var child = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        child.Environment.Clear();
        foreach (var pair in environment.Environment)
        {
            child.Environment[pair.Key] = pair.Value;
        }

        return child;
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start a signing process.");
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await error.ConfigureAwait(false);
        return (process.ExitCode, await output.ConfigureAwait(false));
    }
}
