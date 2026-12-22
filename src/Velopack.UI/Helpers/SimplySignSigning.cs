// <copyright file="SimplySignSigning.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Text.Json;
using FluentValidation.Results;
using Refit;
using SafeSign.Providers;
using SafeSign.Providers.Certum;
using SafeSign.Providers.Shared;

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
    private static readonly string[] CertumSessionCredentials = ["CERTUM_SIMPLYSIGN_TOTP_SECRET", "CERTUM_OTP_URI", "CERTUM_TOTP_SECRET", "CERTUM_SIMPLYSIGN_REFRESH_TOKEN", "CERTUM_SIMPLYSIGN_ACCESS_TOKEN"];
    private static readonly string[] CertumAccountVariables = ["CERTUM_SIMPLYSIGN_EMAIL", "CERTUM_USER_ID", "CERTUM_USERNAME"];
    private static readonly string[] EnvironmentPrefixes = ["CERTUM_", "SAFESIGN_", "AWS_", "AZURE_", "GOOGLE_", "VAULT_", "OCI_", "DIGICERT_", "SSLCOM_", "CSC_", "SIGNSERVER_", "FORTANIX_", "CODESIGNSECURE_", "GARASIGN_", "SIGNPATH_", "VENAFI_"];
    private static readonly string[] ExtraPayloadExtensions = [".efi", ".sys", ".ocx", ".scr", ".cpl", ".msi", ".msp", ".mst", ".cab", ".cat", ".ps1", ".psm1", ".psd1", ".ps1xml", ".cdxml", ".psc1", ".vbs", ".vbe", ".js", ".wsf"];

    /// <summary>Gets the SafeSign provider catalog.</summary>
    internal static IReadOnlyList<string> Providers { get; } = Array.AsReadOnly<string>(["certum", "file", "store", "aws-kms", "azure-artifact-signing", "azure-key-vault", "google-cloud-kms", "hashicorp-vault", "oracle-kms", "digicert-keylocker", "sslcom-esigner", "csc", "keyfactor-signserver", "fortanix-dsm", "encryption-consulting", "garasign", "signpath", "venafi-codesign"]);

    /// <summary>Gets the digest algorithms supported by SafeSign.</summary>
    internal static IReadOnlyList<string> Hashes { get; } = Array.AsReadOnly<string>(["SHA256", "SHA384", "SHA512"]);

    /// <summary>Resolves an explicit override or the executable shipped with the application.</summary>
    /// <param name="model">The signing settings.</param>
    /// <returns>An absolute executable path without searching PATH or the working directory.</returns>
    internal static string ResolveExecutablePath(VelopackModel model) =>
        string.IsNullOrWhiteSpace(model.SimplySignExecutablePath)
            ? Path.Combine(AppContext.BaseDirectory, "tools", "SafeSign", "SafeSign.exe")
            : model.SimplySignExecutablePath;

    /// <summary>Returns a configuration error or null when SafeSign is ready.</summary>
    /// <param name="model">The signing settings.</param>
    /// <returns>The configuration error, if any.</returns>
    internal static string? GetValidationError(VelopackModel model)
    {
        using var errors = GetValidationErrors(model).GetEnumerator();
        return errors.MoveNext() ? errors.Current.ErrorMessage : null;
    }

    internal static IEnumerable<ValidationFailure> GetValidationErrors(VelopackModel model)
    {
        var executable = ResolveExecutablePath(model);
        if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathFullyQualified(executable) ||
            !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
        {
            yield return new(nameof(model.SimplySignExecutablePath), "SafeSign.exe is unavailable. Use a build that includes SafeSign or choose an installed SafeSign.exe in the override field.");
        }

        if (!ContainsProvider(model.SafeSignProvider))
        {
            yield return new(nameof(model.SafeSignProvider), "Select a supported SafeSign provider.");
        }

        if (!IsSupportedHash(model.SafeSignHash))
        {
            yield return new(nameof(model.SafeSignHash), "Select SHA256, SHA384, or SHA512 for the SafeSign hash.");
        }

        if (!IsSupportedHash(model.SafeSignTimestampHash))
        {
            yield return new(nameof(model.SafeSignTimestampHash), "Select SHA256, SHA384, or SHA512 for the SafeSign timestamp hash.");
        }

        if (!string.IsNullOrWhiteSpace(model.SafeSignDescriptionUrl) &&
            (!Uri.TryCreate(model.SafeSignDescriptionUrl, UriKind.Absolute, out var descriptionUrl) ||
             (descriptionUrl.Scheme != Uri.UriSchemeHttp && descriptionUrl.Scheme != Uri.UriSchemeHttps) || !string.IsNullOrEmpty(descriptionUrl.UserInfo)))
        {
            yield return new(nameof(model.SafeSignDescriptionUrl), "Enter a valid HTTP or HTTPS signature description URL without credentials.");
        }

        if (!string.IsNullOrWhiteSpace(model.SignParams) || !string.IsNullOrWhiteSpace(model.SignTemplate) || !string.IsNullOrWhiteSpace(model.AzureTrustedSignFile))
        {
            yield return new(nameof(model.UseSimplySign), "Clear Sign Params, Sign Template and Azure Trusted Sign File when using SafeSign.");
        }

        if (!string.IsNullOrWhiteSpace(model.SafeSignTimestampUrl) && (!Uri.TryCreate(model.SafeSignTimestampUrl, UriKind.Absolute, out var timestamp) ||
            (timestamp.Scheme != Uri.UriSchemeHttp && timestamp.Scheme != Uri.UriSchemeHttps) || !string.IsNullOrEmpty(timestamp.UserInfo)))
        {
            yield return new(nameof(model.SafeSignTimestampUrl), "Enter an HTTP or HTTPS timestamp URL without credentials.");
        }

        if (ParseEnvironment(model.SafeSignEnvironment, out var environment) is { } environmentError)
        {
            yield return new(nameof(model.SafeSignEnvironment), environmentError);
        }

        if (model.SafeSignProvider != "certum")
        {
            yield break;
        }

        if (GetCertumAccount(model, environment) is null)
        {
            yield return new(nameof(model.SimplySignEmail), "Enter your Certum SimplySign email address or username.");
        }

        if (string.IsNullOrWhiteSpace(model.SimplySignToken) || IsCertumCode(model.SimplySignToken))
        {
            yield break;
        }

        yield return new(nameof(model.SimplySignToken), "The SimplySign authenticator code must contain exactly six digits.");
    }

    internal static bool IsCertumCode(string value) => value.Length == 6 && !value.AsSpan().ContainsAnyExceptInRange('0', '9');

    internal static string? GetCertumAccount(VelopackModel model)
    {
        _ = ParseEnvironment(model.SafeSignEnvironment, out var environment);
        return GetCertumAccount(model, environment);
    }

    private static string? GetCertumAccount(VelopackModel model, Dictionary<string, string> environment)
    {
        if (!string.IsNullOrWhiteSpace(model.SimplySignEmail))
        {
            return model.SimplySignEmail.Trim();
        }

        foreach (var name in CertumAccountVariables)
        {
            var account = GetEnvironmentValue(environment, name);
            if (!string.IsNullOrWhiteSpace(account))
            {
                return account.Trim();
            }
        }

        return null;
    }

    internal static bool NeedsCertumCode(VelopackModel model)
    {
        if (model.SafeSignProvider != "certum" || !string.IsNullOrWhiteSpace(model.SimplySignToken))
        {
            return false;
        }

        _ = ParseEnvironment(model.SafeSignEnvironment, out var environment);
        if (!string.IsNullOrWhiteSpace(GetValue("CERTUM_SIMPLYSIGN_OTP")) || !string.IsNullOrWhiteSpace(GetValue("CERTUM_OTP")))
        {
            return false;
        }

        foreach (var name in CertumSessionCredentials)
        {
            if (!string.IsNullOrWhiteSpace(GetValue(name)))
            {
                return false;
            }
        }

        return true;

        string? GetValue(string name) => GetEnvironmentValue(environment, name);
    }

    private static string? GetEnvironmentValue(Dictionary<string, string> environment, string name) =>
        environment.TryGetValue(name, out var value) ? value : Environment.GetEnvironmentVariable(name);

    internal static async Task<string?> PrepareCertumAccessTokenAsync(VelopackModel model, string? certumCode, CancellationToken cancellationToken, string? certumAccount = null)
    {
        if (model.SafeSignProvider != "certum")
        {
            return null;
        }

        var settings = new ProcessStartInfo();
        ConfigureEnvironment(settings, model, certumCode);
        var environment = settings.Environment;
        if (!string.IsNullOrWhiteSpace(certumAccount))
        {
            environment["CERTUM_SIMPLYSIGN_EMAIL"] = certumAccount.Trim();
        }

        // SafeSign checks short option aliases as environment keys too. On Windows,
        // its "username" alias would otherwise pick up USERNAME ahead of the Certum account.
        var providerSettings = new ProviderSettings([], name =>
            name.StartsWith("CERTUM_", StringComparison.OrdinalIgnoreCase) && environment.TryGetValue(name, out var value) ? value : null);
        try
        {
            var options = CertumOptions.FromSettings(providerSettings);
            if (options.AccessToken is { Length: > 0 } accessToken)
            {
                return accessToken;
            }

            var token = await CertumRequests.AcquireTokenAsync(new RefitSettings(), options, TimeProvider.System, cancellationToken).ConfigureAwait(false);
            return token.Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var message = ex switch
            {
                ProviderRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
                    "Certum rejected the sign-in (HTTP 401). Check the Certum account and use a fresh SimplySign authenticator code.",
                ProviderRequestException { StatusCode: { } status } =>
                    $"Certum SimplySign did not complete sign-in (HTTP {(int)status}).",
                HttpRequestException or ApiRequestException =>
                    "Velopack UI could not complete the network request to Certum SimplySign. Check the connection and retry.",
                ProviderConfigurationException =>
                    "Certum SimplySign could not read its account or session settings. Check the Certum configuration.",
                _ => "Velopack UI could not complete Certum SimplySign sign-in.",
            };
            throw new InvalidOperationException(message, ex);
        }
    }

    /// <summary>Sets credentials on the packaging process and returns its signing template.</summary>
    /// <param name="startInfo">The packaging process configuration.</param>
    /// <param name="model">The signing settings.</param>
    /// <returns>The custom signing template.</returns>
    /// <param name="certumAccessToken">The access token for this operation, if any.</param>
    internal static string Configure(ProcessStartInfo startInfo, VelopackModel model, string? certumAccessToken = null)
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

        ConfigureEnvironment(startInfo, model, certumAccessToken: certumAccessToken);

        // The wrapper uses ArgumentList to launch SafeSign. Provider credentials stay in the child environment.
        return $"\"{wrapper}\" --safesign-file {{{{file}}}}";
    }

    /// <summary>Configures private SafeSign options for packaging or standalone signing.</summary>
    internal static void ConfigureEnvironment(ProcessStartInfo startInfo, VelopackModel model, string? certumCode = null, string? certumAccessToken = null)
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

        startInfo.Environment[ExecutableVariable] = ResolveExecutablePath(model);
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

        if (GetCertumAccount(model, environment) is { } account)
        {
            startInfo.Environment["CERTUM_SIMPLYSIGN_EMAIL"] = account;
        }

        if (!string.IsNullOrWhiteSpace(certumAccessToken))
        {
            foreach (var name in CertumSessionCredentials)
            {
                startInfo.Environment.Remove(name);
            }

            startInfo.Environment.Remove("CERTUM_SIMPLYSIGN_OTP");
            startInfo.Environment.Remove("CERTUM_OTP");
            startInfo.Environment["CERTUM_SIMPLYSIGN_ACCESS_TOKEN"] = certumAccessToken;
            return;
        }

        var otp = certumCode ?? model.SimplySignToken;
        if (string.IsNullOrWhiteSpace(otp))
        {
            return;
        }

        foreach (var name in CertumSessionCredentials)
        {
            startInfo.Environment.Remove(name);
        }

        startInfo.Environment["CERTUM_SIMPLYSIGN_OTP"] = otp;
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
        var signExclude = CreateSigningRegex(model.SignExclude);
        var packageExclude = CreateSigningRegex(model.ExcludeRegex);
        foreach (var file in Directory.EnumerateFiles(packDirectory, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsVelopackPe(file))
            {
                ValidateTemplatePath(file);
            }

            if (IsAdditionalPayload(file) && signExclude?.IsMatch(file) != true && packageExclude?.IsMatch(file) != true)
            {
                await SignFileAsync(file, packStartInfo, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Checks the actual full-package payload before allowing it to be published.</summary>
    internal static async Task VerifyPackedPayloadAsync(string packDirectory, string outputDirectory, string channel, VelopackModel model, CancellationToken cancellationToken)
    {
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(outputDirectory, $"assets.{channel}.json"), cancellationToken).ConfigureAwait(false));
        string? fullPackage = null;
        foreach (var asset in manifest.RootElement.EnumerateArray())
        {
            if (asset.GetProperty("Type").GetString() == "Full")
            {
                fullPackage = asset.GetProperty("RelativeFileName").GetString();
                break;
            }
        }

        if (string.IsNullOrEmpty(fullPackage) || fullPackage != Path.GetFileName(fullPackage))
        {
            throw new InvalidDataException($"Could not find the full package for channel '{channel}' to verify its signatures.");
        }

        await using var package = await ZipFile.OpenReadAsync(Path.Combine(outputDirectory, fullPackage), cancellationToken).ConfigureAwait(false);
        var exclude = CreateSigningRegex(model.SignExclude);
        var scratch = Directory.CreateTempSubdirectory("velopack-signature-check-");
        try
        {
            foreach (var entry in package.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entry.FullName.StartsWith("lib/app/", StringComparison.Ordinal) || string.IsNullOrEmpty(entry.Name) ||
                    (!IsVelopackPe(entry.Name) && !IsAdditionalPayload(entry.Name)))
                {
                    continue;
                }

                var relativePath = entry.FullName[8..].Replace('/', Path.DirectorySeparatorChar);
                if (exclude?.IsMatch(Path.Combine(packDirectory, relativePath)) == true)
                {
                    continue;
                }

                var extension = Path.GetExtension(entry.Name).ToLowerInvariant();
                var file = Path.Combine(scratch.FullName, "payload" + (extension == ".node" ? ".dll" : extension));
                await entry.ExtractToFileAsync(file, overwrite: true, cancellationToken).ConfigureAwait(false);
                var signed = SafeSignPackages.IsPackage(file)
                    ? SafeSignPackages.PreserveExistingSignature(file)
                    : IsVelopackPe(file)
                        ? NativeMethods.VerifyAuthenticode(file) is 0 or 0x800B0109 or 0x800B010A or 0x800B0101
                        : (await InspectAuthenticodeAsync(file, cancellationToken).ConfigureAwait(false)).Signed;
                if (!signed)
                {
                    throw new InvalidOperationException($"The '{channel}' package contains an unsigned or invalidly signed file: {relativePath}. Nothing was published.");
                }
            }
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    private static Regex? CreateSigningRegex(string? pattern) =>
        string.IsNullOrWhiteSpace(pattern) ? null : TimedRegex.Create(pattern, RegexOptions.None, TimeSpan.FromSeconds(2));

    private static bool IsVelopackPe(string file) => Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".dll" or ".node";

    private static bool IsAdditionalPayload(string file)
    {
        var extension = Path.GetExtension(file);
        return SafeSignPackages.IsPackage(file) || Array.Exists(ExtraPayloadExtensions, candidate => string.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase));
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

        for (var attempt = 0; ; attempt++)
        {
            var (exitCode, outputText, errorText) = await RunAsync(signer, cancellationToken).ConfigureAwait(false);
            if (exitCode == 0)
            {
                break;
            }

            // Provider diagnostics can contain credentials. Report only fixed descriptions.
            var (reason, retry) = DescribeSignFailure(errorText + "\n" + outputText);
            if (!retry || attempt >= 2)
            {
                throw new InvalidOperationException($"SafeSign failed for '{file}' (exit code {exitCode}). {reason}");
            }

            File.Delete(output);
            await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 5 : 15), cancellationToken).ConfigureAwait(false);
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

    private static (string Reason, bool Retry) DescribeSignFailure(string details)
    {
        if (details.Contains("429", StringComparison.Ordinal) && (details.Contains("HTTP", StringComparison.OrdinalIgnoreCase) || details.Contains("Too Many Requests", StringComparison.OrdinalIgnoreCase)))
        {
            return ("The signing or timestamp service rate-limited the request (HTTP 429).", true);
        }

        if (details.Contains("HTTP 502", StringComparison.OrdinalIgnoreCase) || details.Contains("HTTP 503", StringComparison.OrdinalIgnoreCase) ||
            details.Contains("HTTP 504", StringComparison.OrdinalIgnoreCase) || details.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return ("The signing or timestamp service was temporarily unavailable or timed out.", true);
        }

        if (details.Contains("timestamp", StringComparison.OrdinalIgnoreCase))
        {
            return ("SafeSign reported a timestamp failure. Check the configured timestamp service.", false);
        }

        if (details.Contains("HTTP 401", StringComparison.OrdinalIgnoreCase) || details.Contains("HTTP 403", StringComparison.OrdinalIgnoreCase))
        {
            return ("The signing service rejected the session or certificate permissions.", false);
        }

        if (details.Contains("Certum", StringComparison.OrdinalIgnoreCase) && details.Contains("task", StringComparison.OrdinalIgnoreCase))
        {
            return ("Certum did not complete the signing task. Check the signing card and its authorization.", false);
        }

        return ("SafeSign returned an unclassified signing error.", false);
    }

    private static bool IsNuGetPackage(string file) => Path.GetExtension(file).ToLowerInvariant() is ".nupkg" or ".snupkg";

    private static async Task<(bool Signed, bool Timestamped)> InspectAuthenticodeAsync(string file, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsVelopackPe(file))
        {
            var (trust, timestamped) = NativeMethods.InspectAuthenticode(file);
            return trust switch
            {
                0 or 0x800B0109 or 0x800B010A or 0x800B0101 => (true, timestamped),
                0x800B0100 => (false, false), // TRUST_E_NOSIGNATURE.
                _ => throw new InvalidOperationException($"The file '{file}' has an invalid Authenticode signature (0x{trust:X8}). Signing was stopped to preserve the original file."),
            };
        }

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
            var (exitCode, output, _) = await RunAsync(probe, timeout.Token).ConfigureAwait(false);
            return (exitCode, output);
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

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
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

        return (process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }
}
