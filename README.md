# Velopack.UI — by Chris Pulman

<img alt="Velopack.UI Application Logo" src="src/Velopack.UI/Images/Application.png" width="128" />

A simple, focused desktop UI for building and publishing .NET application installers powered by Velopack.

Velopack.UI helps you:
- Configure metadata (App ID, Version, Title, Description, Authors)
- Curate installer content via drag and drop (tree view)
- Configure Velopack pack options including channel, runtime, release notes, delta mode, excludes, frameworks, shortcuts, portable/installer output, SafeSign, Azure Trusted Signing, and MSI installers
- Publish releases to your chosen destination with an upload queue and progress

Important: Do not run Velopack.UI as Administrator. Windows drag and drop is restricted in elevated apps and will not work.


## Contents
- Create your .NET application to package
- Quick start for Velopack.UI
- Features overview
- Packaging workflow with Velopack.UI
- Prepare a third‑party app for packaging
- Code signing (Sign Params and Sign Template)
- [SafeSign signing](#safesign-signing) — [provider configuration](#provider-configuration), [supported formats and usage](#supported-formats-and-usage), [verification and troubleshooting](#signing-verification-and-troubleshooting)
- Publishing destinations
- Tips, troubleshooting, and FAQs

### Create your .NET application to package
Before using Velopack.UI, ensure your application is built and ready for packaging:
- Build your app in Release mode for the target runtime (framework‑dependent or self‑contained).
- Add the Velopack NuGet package to your project `<PackageReference Include="Velopack" Version="1.2.0" />`.
- Add an `UpdateManager` to your app to handle updates.
- Add the Velopack bootstrapper/setup to your project `VelopackApp.Build().Run()` [see Velopack docs](https://docs.velopack.io/getting-started/csharp).
- Collect the output: the main EXE plus all required DLLs/content.

### Quick start for Velopack.UI
1) Prerequisites
   - Windows 10/11
   - .NET 10 SDK if you build Velopack.UI from source; release installers include the runtime
   - [Latest Velopack.UI release](https://github.com/ChrisPulman/Velopack.UI/releases/latest)
   - Your application’s build output (Release) ready to package (EXE + all dependencies)
   - A code signing solution (optional but recommended).
2) Launch Velopack.UI (not elevated)
   - Running as Admin disables drag and drop.
3) Create or open a project
   - Project menu → Create New or Open. Save regularly.
4) Add application assets
   - Use the Installer Package Content panel and drag in your built files/folders. Ensure your main executable is included at the root of the content.
5) Modify / Fill out Package Details
   - App ID, Version (or enable Set Version Manually), Title, Description, Authors. This information will be read automatically from the EXE if it exists and the fields are left blank.
6) Choose output folders
   - Output: Content Folder → where Velopack builds the nupkg content.
   - Output: Releases Folder → where final releases (RELEASES, packages, MSI) are written.
7) Configure upload location
   - Pick/edit a connection (Project → Edit Connection). See Publishing destinations for examples.
8) Adjust Velopack options
   - Channel/runtime, delta mode, release notes, framework bootstrapping, shortcuts, output suppression, SafeSign or other signing options, and MSI installers.
9) Publish
   - Publish Only Update Files → push update artifacts only.
   - Publish Complete Setup → push full bootstrapper/setup as well as update artifacts.
10) Always publish to the same content folder to maintain update continuity.
   - Increment the version for each release. Do not reuse versions.
   - The base folder for the installers can contain multiple apps (different App IDs).
   - For File System output, the folder selected in Edit Connection is the project/output root.
   - Velopack.UI writes only the `.velo` project file at the root and derives two child folders from it: `PackageFiles` and `Releases`.
   - `Releases` contains Velopack output such as release indexes, nupkg files, portable zips, and setup executables. This is the folder you point users to for downloads and retain for future updates.
   - `PackageFiles` is a staging folder recreated from the original source paths stored in the `.velo` project whenever publishing runs.


### Features overview
- Package Details editor
  - App ID, Versioning (manual toggle), Title, Description, Authors
- Content authoring
  - Drag and drop files/folders into a structured tree
  - File detail pane (size, last edit, source path, icon)
- Output configuration
  - Separate content and releases output folders
- Publishing
  - Upload queue with progress and status per file
  - Two publish modes: Update-only and Complete setup
- Velopack options
  - Channel and runtime selection
  - Release notes, delta mode, package exclude regex, and framework bootstrapping
  - Portable/installer suppression and shortcut locations
  - Signing with all 18 SafeSign providers, configurable hashes and timestamps, Authenticode metadata, and standalone signed copies
  - Alternative signing with Sign Params, Sign Template, Sign Exclude, Sign Parallel, and Azure Trusted Signing metadata
  - MSI installer generation
- Project management
  - New, Open, Save, Save As


### Packaging workflow with Velopack.UI
1) Define Package Details
   - App ID: A unique, stable identifier for your app (do not change once released).
   - Version: Semantic-like version string. If Set Version Manually is off, the tool may infer version from your files or previous releases; turn it on to specify explicitly.
   - Title/Description/Authors: Shown in installer metadata and release notes.
2) Curate Installer Content
   - Drag and drop your release build output. Include your main EXE at the root.
   - Keep only the files your app needs. Remove development artifacts (pdbs, test data) unless you intend to ship them.
3) Set Outputs
   - Content Folder: temporary content staging.
   - Releases Folder: final packages and RELEASES file appear here.
4) Configure Upload Location
   - Select a saved connection or Edit Connection to define a new one (see Publishing destinations).
5) Configure Velopack Options
   - Channel/runtime: select a Windows channel preset or type a custom name. Use **Additional channels** to build and publish several feeds in one run. Every channel uses the same staged files and **Runtime** setting. For architecture-specific builds, supply the matching published files and runtime in separate runs.
   - Delta Mode: choose BestSpeed, BestSize, or None.
   - Release notes/exclude/frameworks/shortcuts: maps directly to Velopack `vpk pack` options.
   - Signing: choose SafeSign and configure a certificate or provider, or configure a custom Velopack signing method.
   - Generate MSI installer: optionally create a Windows Installer package alongside Setup.exe.
6) Publish
   - Use Publish Only Update Files for incremental update deployments.
   - Use Publish Complete Setup when you want to distribute the full installer as well.


### Prepare a third‑party app for packaging
Use this checklist to make an external application ready for packaging with Velopack.UI:
- Build the app in Release mode for the target runtime (framework‑dependent or self‑contained as needed).
- Collect the output: the main EXE plus all required DLLs/content.
- Ensure the app runs from a folder without installers (portable run). Fix missing dependencies.
- Choose a stable App ID (unchanging across releases) and a versioning strategy.
- Provide an application icon (ICO) and optional splash asset.
- If signing:
  - Decide the signing method (SafeSign with a local certificate, certificate store or remote provider, or a custom Velopack signer).
  - Keep secrets out of source: prefer environment variables, CI secrets, or secure key stores.
- Decide on a publishing destination and set up credentials (see below).
- In Velopack.UI:
  1. Enter Package Details.
  2. Drag in the app’s files to Installer Package Content.
  3. Set output folders.
  4. Configure signing.
  5. Configure upload location.
  6. Publish.


### Code signing (Sign Params and Sign Template)
For most signing workflows, see [SafeSign signing](#safesign-signing). Velopack also supports configurable external signers through the following advanced options. A trusted certificate and valid signatures help Windows establish the publisher and detect changes to signed files.

[Velopack Signing Docs](https://docs.velopack.io/packaging/signing)

- Sign Params
  - A parameter string used by the underlying signing tool. Typical values include digest algorithms, certificate details, and timestamp servers.
  - Example (PFX using SignTool):
    - /fd sha256 /a /f "C:\certs\mycert.pfx" /p %PFX_PASSWORD% /tr http://timestamp.digicert.com /td sha256
  - Guidance:
    - Prefer environment variables for secrets (e.g., %PFX_PASSWORD%).
    - Use a reliable RFC‑3161 timestamp service (e.g., DigiCert, GlobalSign).
    - Ensure your certificate is valid for code signing and not expired.

- Sign Template
  - An advanced template allowing fine‑grained control over which files are signed and how. This is useful when you want to sign only specific file types (e.g., .exe, .dll, .msi) or customize commands per artifact.
  - Keep your template in source control without secrets. Substitute secrets at build time via environment variables or your CI.
  - See the official Velopack packaging docs for template structure and supported variables:  [Velopack Packaging](https://docs.velopack.io/category/packaging)

#### Tips
- Sign your binaries and also the installer artifacts to minimize SmartScreen prompts.
- If you use a hardware token or cloud signing (e.g., Azure Code Signing), adapt Sign Params/Template to your provider’s CLI.
- Test locally first; then replicate in CI using the same parameters.


### Publishing destinations
Velopack supports multiple publishing options. In Velopack.UI, set the Upload Location and Edit Connection accordingly. Common destinations include:
- GitHub Releases: publish packages, RELEASES, and setup artifacts to a GitHub repository release.
- Cloud object storage (e.g., S3, Azure Blob, DigitalOcean Spaces): host your releases behind HTTPS.
- Generic web/FTP server: publish to a web directory that your app will use for updates.
- Local/network folder: useful for testing / internal / self distribution.

GitHub Releases uses GitHub CLI authentication by default. Install `gh`, run `gh auth login --web --hostname github.com --scopes repo`, then paste a repository URL such as `https://github.com/ChrisPulman/Velopack.UI` in the GitHub Releases connection editor. Velopack.UI uses `gh release create` for a new tag and `gh release upload --clobber` for an existing tag, so personal access tokens do not need to be stored in `.velo` files.

In **Edit Connection**, **Sign in with GitHub CLI** checks your saved account first. If GitHub CLI opens a terminal, press Enter there when prompted and wait for the terminal sign-in to finish. Velopack UI then reuses the active account saved by GitHub CLI.

For GitHub publishing, Velopack.UI retrieves the previous release's full package for each selected channel from the repository and builds in a fresh working directory. The local `Releases` folder receives the new artifacts. Set **Delta Mode** to **BestSpeed** or **BestSize** to generate deltas when the channel has a previous release. A new channel starts with a full package. The feed attached to each GitHub release lists the packages uploaded to that release.

For exact configuration strings and provider‑specific options, refer to the Velopack packaging docs: [Velopack Packaging](https://docs.velopack.io/category/packaging)


### Tips, troubleshooting, and FAQs
- Drag & drop not working
  - Ensure Velopack.UI is not running as Administrator.
- Versioning mistakes
  - Don’t reuse older versions. Increment versions for each release. Changing App ID breaks update continuity.
- MSI installer
  - If the MSI is missing, check that **Generate MSI installer** is selected and installer creation is enabled.
- Signing failures
  - Check certificate access, passwords, and timestamp server availability. Try signing a single file with your params to validate.
- Upload errors
  - Validate credentials/permissions and that the destination path exists. Check network/firewall and retry.

### SafeSign signing

[SafeSign](https://github.com/glennawatson/SafeSign) provides native file signing with local certificates and remote signing services. Velopack.UI integrates the SafeSign CLI for automatic packaging and for signing a separate copy of an existing file. Remote providers receive the signing digest rather than the complete payload. Provision a code-signing certificate and access to its matching private key before configuring a provider.

#### Install and configure

Windows x64 builds and installers bundle SafeSign 1.5.0 under `tools/SafeSign`, including its [MIT license](https://github.com/glennawatson/SafeSign/blob/v1.5.0/LICENSE). Leave **SafeSign.exe Override (Optional)** blank to use it. The build downloads the pinned upstream Windows x64 archive and verifies its SHA-256 before inclusion. Existing saved executable paths remain explicit overrides. For another version or architecture, install the .NET tool from PowerShell (requires a compatible .NET SDK), or download an executable from the [SafeSign releases](https://github.com/glennawatson/SafeSign/releases).

```powershell
dotnet tool install --global SafeSign
safesign --version
safesign providers
safesign formats
(Get-Command safesign.exe).Source
```

When the global tool is already installed, use `dotnet tool update --global SafeSign`. Select the full path reported by `Get-Command`, usually under the current user's `.dotnet\tools`. A standalone SafeSign executable can also be selected using **Browse**. The provider and format commands list the capabilities of your installed version.

1. Open or create a `.velo` project and add your application binaries to **Installer Package Content**.
2. In the Velopack options, clear **Sign Params**, **Sign Template**, and **Azure Trusted Sign File**. Enable **SafeSign signing** for automatic signing during packaging.
3. Choose **SafeSign Provider**. Optionally browse to **SafeSign.exe Override (Optional)** to use your own executable.
4. Enter the settings for your selected provider from the examples below into **SafeSign Session Environment (Not Saved)**, or supply them in the environment before starting Velopack.UI.
5. Configure the signature options and any **Sign Exclude** pattern. Select **Generate MSI installer** if you want Windows Installer output, and leave **No Installer** unchecked.
6. Test the configuration with **Sign a copy of a file**. Once satisfied, choose your publishing destination and use **Publish Complete Setup** or **Publish Only Update Files**.

| Field | Configuration and effect |
| --- | --- |
| SafeSign Timestamp URL | Defaults to `http://timestamp.digicert.com`. Use your provider's recommended RFC 3161 service, for example `http://time.certum.pl` or `http://timestamp.acs.microsoft.com`. Clear the URL if intentionally signing without a timestamp. |
| File Hash | SHA256 (default), SHA384 or SHA512. The selected provider, key and format must support the algorithm. |
| Timestamp Hash | SHA256 (default), SHA384 or SHA512, independently of the file hash. Used when a timestamp URL is configured and the format supports timestamping. |
| Signature Description | Optional program name for Authenticode, for example `Example Desktop App`. |
| Signature Description URL | Optional public HTTP(S) program URL, for example `https://example.com/products/desktop`. URLs must not contain credentials. |
| Sign NuGet archives without signing files inside them | When selected, SafeSign signs the NuGet archive itself and leaves the contained binaries unchanged (`--skip-package-contents`). Otherwise, SafeSign also signs unsigned EXE and DLL entries in the package. |
| Sign Exclude | Optional regular expression applied to automatic signing paths. Example: `(?i)[\\/]third-party[\\/]` excludes files beneath a folder named `third-party`. |
| Sign a copy of a file | Select a format supported by SafeSign and a new destination with the same extension. Uses the configured provider, digests, timestamp and metadata independently of a packaging run. |

Velopack modifies executable resources before it invokes SafeSign for PE payloads. The other supported formats are signed in staging before the release package is created. Setup EXE and optional MSI are signed after generation. The original application files remain intact, and existing signatures are preserved. Before publishing with SafeSign enabled, Velopack.UI checks the signable files in the full package and stops if a file is unsigned or its signature is invalid. An explicit **Sign Exclude** still applies.

The Velopack-generated full and delta `.nupkg` files are managed update containers. Their bytes, the embedded Setup payload and the release indexes must agree. Do not re-sign or modify those files in the `Releases` folder after packaging. If you need a separate signed NuGet archive for another distribution channel, sign a copy outside the Velopack release feed.

#### Provider configuration

Each example below is a template for **SafeSign Session Environment (Not Saved)**. Select the listed provider, replace placeholders with your provisioned account settings, and paste one `NAME=value` per line. Paths can contain spaces without surrounding quotes. Optional lines can be omitted. The editor accepts environment variable names for signing providers, with unique names and a single value per line. It does not expand PowerShell expressions, shell variables or secret references in the text.

Instead of entering credentials into the editor, you can set the same variables in a PowerShell session or inject them through a CI secret manager before starting the application. Session settings override inherited values for the specified names. Authenticator codes and environment entries are not serialized into the `.velo` file. Non-secret project preferences such as the chosen provider, digest options and Certum email can be saved. Use only the settings for the selected provider and re-enter session credentials when reopening the project.

The examples target the SafeSign 1.5.0 provider implementation and Velopack.UI's compatibility mappings. See the [SafeSign provider documentation](https://github.com/glennawatson/SafeSign/blob/v1.5.0/README.md#supported-signing-providers) for additional CLI-only options. For the direct CLI, use native environment variable names rather than Velopack.UI-specific aliases.

##### 1. Certum SimplySign Cloud — `certum`

When Certum is selected, supply an account email address or username in **Certum Email or Username**, `CERTUM_SIMPLYSIGN_EMAIL`, `CERTUM_USER_ID`, or `CERTUM_USERNAME`. When you publish or sign a copy without configured signing credentials, Velopack.UI shows the account in the authenticator dialog, requests a six-digit code, and uses the resulting Certum session for all files in that operation.

```text
CERTUM_SIMPLYSIGN_EMAIL=developer@example.com
CERTUM_SIMPLYSIGN_REFRESH_TOKEN=<refresh-token>
```

Authentication alternatives include `CERTUM_SIMPLYSIGN_TOTP_SECRET` (Base32 secret), `CERTUM_OTP_URI` (complete authenticator URI), `CERTUM_SIMPLYSIGN_OTP` (a current six-digit code), and `CERTUM_SIMPLYSIGN_ACCESS_TOKEN` (a valid access token). Optional selectors are `CERTUM_SIMPLYSIGN_CARD_SERIAL` and `CERTUM_CERT_FINGERPRINT` (SHA-256 fingerprint), with `CERTUM_SIMPLYSIGN_ENDPOINT` available for a custom service endpoint. For provisioned integrations, SafeSign also accepts `CERTUM_SIMPLYSIGN_CERTIFICATE_CHAIN_PATH`, `CERTUM_SIMPLYSIGN_CLIENT_ID` and `CERTUM_SIMPLYSIGN_CLIENT_SECRET`. Use the timestamp URL your Certum account recommends.

##### 2. Local PKCS #12 certificate or PEM — `file`

Use a PFX/P12 that contains the signing certificate and private key.

```text
SAFESIGN_CERT_FILE=C:\certs\codesign.pfx
SAFESIGN_CERT_PASSWORD=<pfx-password>
```

Velopack.UI also accepts `SAFESIGN_FILE_PATH` and `SAFESIGN_FILE_PASSWORD` as aliases. For a separate PEM or DER certificate and PEM key, specify:

```text
SAFESIGN_CERT_FILE=C:\certs\codesign.crt
SAFESIGN_KEY_FILE=C:\certs\codesign.key
```

Supply the applicable password when required. Keep private key files outside the Installer Package Content tree and release folders.

##### 3. Windows certificate store — `store`

Select a certificate in your Windows personal store with an accessible private key. Inspect the available certificates with `Get-ChildItem Cert:\CurrentUser\My`.

```text
SAFESIGN_CERT_THUMBPRINT=<certificate-thumbprint>
SAFESIGN_STORE_NAME=My
SAFESIGN_STORE_LOCATION=CurrentUser
```

For a machine certificate, use `LocalMachine` if the current non-elevated user has private key access. Alternatively specify `SAFESIGN_CERT_SUBJECT` to select by subject name. Velopack.UI accepts `SAFESIGN_STORE_THUMBPRINT` as an alias.

##### 4. AWS Key Management Service — `aws-kms`

Use an asymmetric signing key, a corresponding public code-signing certificate, and credentials permitted to call KMS signing.

```text
AWS_REGION=eu-west-2
AWS_KMS_KEY_ID=arn:aws:kms:eu-west-2:123456789012:key/<key-id>
AWS_KMS_CERTIFICATE_PATH=C:\certs\aws-codesign.cer
AWS_ACCESS_KEY_ID=<access-key-id>
AWS_SECRET_ACCESS_KEY=<secret-access-key>
AWS_SESSION_TOKEN=<temporary-credential-token>
```

Omit `AWS_SESSION_TOKEN` for credentials that do not use a session token. Optionally set `AWS_ENDPOINT_URL_KMS` for a custom endpoint. Velopack.UI translates the key ID and certificate path into SafeSign's `key-id` and `cert-file` CLI options. For direct CLI use, supply those two options with `-o`.

##### 5. Azure Key Vault — `azure-key-vault`

Use the certificate's Key Vault name and an Entra ID application permitted to access its certificate and sign with the corresponding key.

```text
AZURE_KEYVAULT_URL=https://example-vault.vault.azure.net
AZURE_KEYVAULT_CERTIFICATE_NAME=windows-codesign
AZURE_TENANT_ID=<tenant-id>
AZURE_CLIENT_ID=<application-client-id>
AZURE_CLIENT_SECRET=<application-client-secret>
```

Optionally pin the certificate version with `AZURE_KEYVAULT_CERTIFICATE_VERSION`. A valid `AZURE_KEYVAULT_ACCESS_TOKEN` can be supplied instead of client credentials. Velopack.UI maps the vault URI, certificate name and version to the corresponding SafeSign CLI options. An explicit alternate certificate chain via `-o chain-file=...` is available in SafeSign's direct CLI rather than the current session editor.

##### 6. Azure Artifact Signing — `azure-artifact-signing`

Configure the regional service endpoint, signing account and certificate profile with a signing identity authorized for the profile.

```text
AZURE_ARTIFACT_SIGNING_ENDPOINT=https://eus.codesigning.azure.net
AZURE_ARTIFACT_SIGNING_ACCOUNT=example-signing-account
AZURE_ARTIFACT_SIGNING_PROFILE=example-public-trust
AZURE_TENANT_ID=<tenant-id>
AZURE_CLIENT_ID=<application-client-id>
AZURE_CLIENT_SECRET=<application-client-secret>
```

The alternate authentication variable is `AZURE_ARTIFACT_SIGNING_ACCESS_TOKEN`. The app recognizes the corresponding `AZURE_CODESIGNING_ENDPOINT`, `AZURE_CODESIGNING_ACCOUNT`, `AZURE_CODESIGNING_PROFILE` and `AZURE_CODESIGNING_ACCESS_TOKEN` aliases. Set the timestamp URL to the one recommended by your Azure signing service.

##### 7. DigiCert ONE / KeyLocker — `digicert-keylocker`

Configure access to the signing manager and identify the code-signing certificate.

```text
DIGICERT_API_KEY=<api-key>
DIGICERT_CERT_ALIAS=windows-codesign
DIGICERT_ENDPOINT=https://<your-digicert-endpoint>
DIGICERT_CLIENT_CERT_FILE=C:\certs\digicert-client.p12
DIGICERT_CLIENT_CERT_PASSWORD=<client-certificate-password>
```

Use the endpoint assigned to your tenant and provide the client authentication certificate when required. Alternatives to certificate alias include `DIGICERT_CERT_ID` and `DIGICERT_KEYPAIR_ID`. A corresponding public certificate can be supplied with `DIGICERT_CERT_FILE`.

##### 8. Encryption Consulting CodeSign Secure — `encryption-consulting`

```text
CODESIGNSECURE_ENDPOINT=https://codesign.example.com
CODESIGNSECURE_CERT_NAME=windows-codesign
CODESIGNSECURE_ACCESS_TOKEN=<access-token>
```

Alternatively use `CODESIGNSECURE_USERNAME` and `CODESIGNSECURE_PASSWORD` for supported account authentication. Optional certificate settings are `CODESIGNSECURE_CERT_FILE`, `CODESIGNSECURE_CLIENT_CERT_FILE` and `CODESIGNSECURE_CLIENT_CERT_PASSWORD`.

##### 9. Fortanix Data Security Manager — `fortanix-dsm`

```text
FORTANIX_ENDPOINT=https://dsm.example.com
FORTANIX_KEY_ID=<security-object-key-id>
FORTANIX_CERT_FILE=C:\certs\fortanix-codesign.cer
FORTANIX_API_KEY=<application-api-key>
```

Use the certificate that matches the remote signing key. `FORTANIX_ACCESS_TOKEN` can be used in place of the API key when supported by your account.

##### 10. Garantir GaraSign — `garasign`

```text
GARASIGN_ENDPOINT=https://garasign.example.com
GARASIGN_KEY_NAME=windows-codesign
GARASIGN_SESSION_TOKEN=<session-token>
GARASIGN_CERT_FILE=C:\certs\garasign-codesign.cer
```

The username/password alternative is `GARASIGN_USERNAME` and `GARASIGN_PASSWORD`. If your service requires mutual TLS, set `GARASIGN_CLIENT_CERT_FILE` and `GARASIGN_CLIENT_CERT_PASSWORD`. Use a key and policy that permit signing and allow time for any required approval.

##### 11. Google Cloud KMS — `google-cloud-kms`

```text
GOOGLE_KMS_KEY_VERSION=projects/example-project/locations/global/keyRings/signing/cryptoKeys/windows-codesign/cryptoKeyVersions/1
GOOGLE_KMS_CERTIFICATE_PATH=C:\certs\google-codesign.cer
GOOGLE_APPLICATION_CREDENTIALS=C:\secure\google-service-account.json
```

Alternatively use `GOOGLE_CLOUD_KMS_ACCESS_TOKEN` for a valid OAuth token (the app also accepts `GOOGLE_OAUTH_ACCESS_TOKEN`). Optionally set `GOOGLE_KMS_ENDPOINT` to an HTTPS service URL without credentials. Velopack.UI passes the key version, certificate path and optional endpoint as CLI options. The service identity needs permission for asymmetric signing with the selected key version.

##### 12. HashiCorp Vault Transit — `hashicorp-vault`

```text
VAULT_ADDR=https://vault.example.com
VAULT_TOKEN=<vault-token>
SAFESIGN_VAULT_KEY=windows-codesign
SAFESIGN_CERT_FILE=C:\certs\vault-codesign.cer
SAFESIGN_VAULT_MOUNT=transit
```

If required, specify `VAULT_NAMESPACE`. The app accepts the aliases `VAULT_TRANSIT_KEY` and `VAULT_CERTIFICATE_PATH`. Ensure the token policy permits signing with the specified Transit key.

##### 13. Keyfactor SignServer — `keyfactor-signserver`

```text
SAFESIGN_SIGNSERVER_URL=https://signserver.example.com
SAFESIGN_SIGNSERVER_WORKER=windows-code-signer
SAFESIGN_CERT_FILE=C:\certs\signserver-codesign.cer
SAFESIGN_SIGNSERVER_TOKEN=<access-token>
```

Use the base URL and worker configured for the signing operation. Supply a token if required by the worker. The app also recognizes `SIGNSERVER_ENDPOINT`, `SIGNSERVER_WORKER`, `SIGNSERVER_CERTIFICATE_PATH` and `SIGNSERVER_ACCESS_TOKEN`.

##### 14. Oracle Cloud Infrastructure KMS — `oracle-kms`

```text
OCI_KMS_CRYPTO_ENDPOINT=https://<vault-crypto-endpoint>
OCI_KMS_KEY_ID=<key-ocid>
SAFESIGN_CERT_FILE=C:\certs\oracle-codesign.cer
OCI_CLI_TENANCY=<tenancy-ocid>
OCI_CLI_USER=<user-ocid>
OCI_CLI_FINGERPRINT=<api-key-fingerprint>
OCI_CLI_KEY_FILE=C:\secure\oci-api-key.pem
```

Use the cryptographic endpoint assigned to the vault. Optional `OCI_KMS_KEY_VERSION_ID` pins a key version. The API signing key authenticates requests to OCI and is distinct from the code-signing key. Velopack.UI also supports `OCI_KMS_CERTIFICATE_PATH`, `OCI_TENANCY_OCID`, `OCI_USER_OCID`, `OCI_FINGERPRINT` and `OCI_PRIVATE_KEY_PATH` aliases. SafeSign supports `OCI_CLI_KEY_CONTENT` for a PEM key supplied in the inherited environment. Use the key-file option for the session editor because it accepts one value per line.

##### 15. SignPath.io — `signpath`

```text
SIGNPATH_ORGANIZATION_ID=<organization-guid>
SIGNPATH_PROJECT_SLUG=example-desktop
SIGNPATH_POLICY_SLUG=release-signing
SIGNPATH_API_TOKEN=<api-token>
SIGNPATH_CERT_FILE=C:\certs\signpath-codesign.cer
```

Use a policy that permits the requesting identity to sign the relevant artifact. Optionally provide `SIGNPATH_ENDPOINT` for your instance. The certificate file may be omitted if the service can supply the certificate. The aliases `SIGNPATH_SIGNING_POLICY_SLUG` and `SIGNPATH_CERTIFICATE_PATH` are accepted by Velopack.UI.

##### 16. SSL.com eSigner — `sslcom-esigner`

```text
SSLCOM_CREDENTIAL_ID=<credential-id>
SAFESIGN_CERT_FILE=C:\certs\sslcom-codesign.cer
SSLCOM_ACCESS_TOKEN=<oauth-access-token>
SSLCOM_TOTP_SECRET=<authenticator-secret>
```

Where account authentication is supported, use `SSLCOM_USERNAME` and `SSLCOM_PASSWORD`, with optional `SSLCOM_CLIENT_ID`. For authentication codes, use `SSLCOM_OTP_URI` or `SSLCOM_OTP` as alternatives to the TOTP secret. Use `SSLCOM_ENDPOINT` and `SSLCOM_TOKEN_ENDPOINT` only when the service requires non-default endpoints.

##### 17. Cloud Signature Consortium — `csc`

Use this provider for a CSC-compatible signing service configured with the correct credential ID and access token.

```text
CSC_ENDPOINT=https://csc.example.com
CSC_CREDENTIAL_ID=<credential-id>
CSC_ACCESS_TOKEN=<oauth-access-token>
CSC_CERT_FILE=C:\certs\csc-codesign.cer
```

If the provider requires separate signature authorization, configure its supported method using `CSC_SAD` (signature activation data), `CSC_PIN`, `CSC_OTP`, `CSC_TOTP_SECRET`, or `CSC_OTP_URI`. Supply the service-specific base URL and authorization parameters.

##### 18. Venafi CodeSign Protect — `venafi-codesign`

```text
VENAFI_ENDPOINT=https://venafi.example.com
VENAFI_KEY_LABEL=windows-codesign
VENAFI_ACCESS_TOKEN=<access-token>
VENAFI_CERT_FILE=C:\certs\venafi-codesign.cer
```

Optionally supply `VENAFI_KEY_ID` to identify the remote signing key. If supported by your account configuration, use `VENAFI_USERNAME` and `VENAFI_PASSWORD` instead of an access token. Select a CodeSign Protect key whose certificate and policy support the intended format.

#### Supported formats and usage

The following table describes the file types accepted by the installed SafeSign 1.5.0 CLI and included in the Velopack.UI signing workflow. To sign them with a configured provider, select **Sign a copy of a file** and choose a source and a new destination with the same extension. For automatic packaging, include the source file in the installer content tree.

| Format | Extensions | Example source → signed copy | Notes |
| --- | --- | --- | --- |
| Windows PE and UEFI | `.exe`, `.dll`, `.sys`, `.ocx`, `.scr`, `.cpl`, `.efi` | `Example.exe` → `Example.signed.exe` | Embedded Authenticode. Driver and UEFI trust requirements depend on the platform and certificate. |
| Windows Installer | `.msi`, `.msp`, `.mst` | `Example.msi` → `Example.signed.msi` | Compound-file signature. For generated MSI output, enable **Generate MSI installer** before publishing. |
| Cabinet archives | `.cab` | `Drivers.cab` → `Drivers.signed.cab` | Embedded cabinet signature. |
| Security catalogs | `.cat` | `Drivers.cat` → `Drivers.signed.cat` | Signs the existing catalog. Create its member hashes before signing. |
| App packages | `.appx`, `.msix`, `.appxbundle`, `.msixbundle` | `Example.msixbundle` → `Example.signed.msixbundle` | Package signature. Use a valid package and a matching publisher certificate. |
| Business Central extension | `.navx` | `Extension.navx` → `Extension.signed.navx` | Signs the NAVX package format. |
| NuGet package | `.nupkg`, `.snupkg` | `Example.1.0.0.nupkg` → `Example.1.0.0.signed.nupkg` | NuGet author signature with optional signing of unsigned embedded binaries. |
| PowerShell and WSH scripts | `.ps1`, `.psm1`, `.psd1`, `.ps1xml`, `.cdxml`, `.psc1`, `.vbs`, `.vbe`, `.js`, `.wsf` | `Deploy.ps1` → `Deploy.signed.ps1` | Adds a format-specific signature block. |
| Visual Studio extension | `.vsix` | `Extension.vsix` → `Extension.signed.vsix` | Requires an RSA signing key. The package signature preserves embedded binaries and is different from the detached signature required by the VS Code Marketplace. |
| RPM v4 | `.rpm` | `example-1.0.0.x86_64.rpm` → `example-1.0.0.signed.rpm` | Native RPM file signing uses SHA-256 file digests. Velopack.UI omits the RFC 3161 timestamp URL for this format. Use the verification rules appropriate to your RPM deployment. |

Debian packages (`.deb`, `.udeb`) require OpenPGP-based signing and are outside SafeSign's supported signing formats. Check `safesign formats` if a newer version changes its format catalog.

##### Package a signed Windows application

For a typical application, add your published `Example.exe`, dependencies, and any supported installer content to the editor. Configure the `file` provider with the PFX example or choose a remote provider. Select SHA256, a timestamp URL, and optional description metadata. Enable **Generate MSI installer**, then publish a complete setup. Inspect the generated Setup EXE and MSI in `Releases`, and the packaged EXE and DLL entries for their publisher signatures.

##### Direct CLI examples for testing a provider

The same kinds of files can be signed directly with the CLI before using Velopack.UI. In PowerShell, set the native environment variables for your provider. For example, in PowerShell 7.2 or later obtain the PFX password interactively without including it in the command arguments:

```powershell
$env:SAFESIGN_CERT_FILE = 'C:\certs\codesign.pfx'
$env:SAFESIGN_CERT_PASSWORD = Read-Host 'PFX password' -MaskInput
safesign sign .\Example.exe --provider file --hash SHA256 --timestamp-url https://timestamp.digicert.com --timestamp-hash SHA256 --description 'Example App' --description-url https://example.com --output .\Example.signed.exe
```

Each of these commands demonstrates one format with the same certificate. Use an unsigned, valid input file from your own build; do not rename unrelated data to simulate a format. Output files are separate from the sources.

```powershell
safesign sign .\Example.dll --provider file --output .\Example.signed.dll
safesign sign .\Driver.sys --provider file --output .\Driver.signed.sys
safesign sign .\Control.ocx --provider file --output .\Control.signed.ocx
safesign sign .\ScreenSaver.scr --provider file --output .\ScreenSaver.signed.scr
safesign sign .\ControlPanel.cpl --provider file --output .\ControlPanel.signed.cpl
safesign sign .\Boot.efi --provider file --output .\Boot.signed.efi
safesign sign .\Example.msi --provider file --output .\Example.signed.msi
safesign sign .\Patch.msp --provider file --output .\Patch.signed.msp
safesign sign .\Transform.mst --provider file --output .\Transform.signed.mst
safesign sign .\Drivers.cab --provider file --output .\Drivers.signed.cab
safesign sign .\Drivers.cat --provider file --output .\Drivers.signed.cat
safesign sign .\Example.appx --provider file --output .\Example.signed.appx
safesign sign .\Example.msix --provider file --output .\Example.signed.msix
safesign sign .\Example.appxbundle --provider file --output .\Example.signed.appxbundle
safesign sign .\Example.msixbundle --provider file --output .\Example.signed.msixbundle
safesign sign .\Extension.navx --provider file --output .\Extension.signed.navx
safesign sign .\Example.1.0.0.nupkg --provider file --output .\Example.1.0.0.signed.nupkg
safesign sign .\Example.1.0.0.snupkg --provider file --skip-package-contents --output .\Example.1.0.0.signed.snupkg
safesign sign .\Deploy.ps1 --provider file --output .\Deploy.signed.ps1
safesign sign .\Module.psm1 --provider file --output .\Module.signed.psm1
safesign sign .\Module.psd1 --provider file --output .\Module.signed.psd1
safesign sign .\Types.ps1xml --provider file --output .\Types.signed.ps1xml
safesign sign .\Commands.cdxml --provider file --output .\Commands.signed.cdxml
safesign sign .\Console.psc1 --provider file --output .\Console.signed.psc1
safesign sign .\Setup.vbs --provider file --output .\Setup.signed.vbs
safesign sign .\Setup.vbe --provider file --output .\Setup.signed.vbe
safesign sign .\Setup.js --provider file --output .\Setup.signed.js
safesign sign .\Setup.wsf --provider file --output .\Setup.signed.wsf
safesign sign .\Extension.vsix --provider file --output .\Extension.signed.vsix
safesign sign .\example-1.0.0.x86_64.rpm --provider file --output .\example-1.0.0.signed.rpm
```

After configuring the appropriate native environment variables, run the command for your provider to test the signing service with an unsigned executable. Choose only the line for your provider.

```powershell
safesign sign .\Example.exe --provider certum --output .\Example.certum-signed.exe
safesign sign .\Example.exe --provider file --output .\Example.file-signed.exe
safesign sign .\Example.exe --provider store --output .\Example.store-signed.exe
safesign sign .\Example.exe --provider azure-artifact-signing --output .\Example.artifact-signed.exe
safesign sign .\Example.exe --provider digicert-keylocker --output .\Example.digicert-signed.exe
safesign sign .\Example.exe --provider encryption-consulting --output .\Example.codesignsecure-signed.exe
safesign sign .\Example.exe --provider fortanix-dsm --output .\Example.fortanix-signed.exe
safesign sign .\Example.exe --provider garasign --output .\Example.garasign-signed.exe
safesign sign .\Example.exe --provider hashicorp-vault --output .\Example.vault-signed.exe
safesign sign .\Example.exe --provider keyfactor-signserver --output .\Example.signserver-signed.exe
safesign sign .\Example.exe --provider oracle-kms --output .\Example.oracle-signed.exe
safesign sign .\Example.exe --provider signpath --output .\Example.signpath-signed.exe
safesign sign .\Example.exe --provider sslcom-esigner --output .\Example.sslcom-signed.exe
safesign sign .\Example.exe --provider csc --output .\Example.csc-signed.exe
safesign sign .\Example.exe --provider venafi-codesign --output .\Example.venafi-signed.exe
```

For AWS KMS, Google Cloud KMS, and Azure Key Vault, pass the public identifiers directly with CLI options as illustrated here (credentials are still provided via native environment variables):

```powershell
safesign sign .\Example.exe --provider aws-kms -o 'key-id=arn:aws:kms:eu-west-2:123456789012:key/<key-id>' -o 'cert-file=C:\certs\aws-codesign.cer' --output .\Example.aws-signed.exe
safesign sign .\Example.exe --provider google-cloud-kms -o 'key-version-name=projects/example-project/locations/global/keyRings/signing/cryptoKeys/windows-codesign/cryptoKeyVersions/1' -o 'cert-file=C:\certs\google-codesign.cer' --output .\Example.google-signed.exe
safesign sign .\Example.exe --provider azure-key-vault -o vault-uri=https://example-vault.vault.azure.net -o cert-name=windows-codesign --output .\Example.azure-signed.exe
```

Close the temporary PowerShell session after testing so that any credentials supplied in process environment variables are discarded.

#### Signing verification and troubleshooting

- **Inspect Windows signatures.** Run `Get-AuthenticodeSignature -LiteralPath .\Example.signed.exe | Format-List Status,SignerCertificate,TimeStamperCertificate`. Repeat for a DLL, installer or Authenticode-compatible script. Check the expected signer and timestamp. A self-signed certificate can establish cryptographic integrity without establishing a publicly trusted chain. For NuGet, run `dotnet nuget verify .\Example.1.0.0.signed.nupkg --all`. Use the validation tools appropriate to your other package formats.
- **Existing signatures.** Velopack.UI preserves existing Authenticode signatures and stops when Windows reports a malformed or unsupported signature. Package formats use structural signature-marker inspection to preserve existing signatures, so independently verify their full integrity and trust before distribution. For new package signatures, SafeSign provides the format-specific signing checks.
- **Authentication failures.** Check the provider selection, identifier, credential expiry and key access. Verify the system clock and refresh authentication where appropriate for Certum or other TOTP-backed services. Test a single file with your current provider settings. Provider CLI errors can contain sensitive data, so Velopack.UI reports a controlled signing failure without copying raw diagnostics into the packaging log.
- **Mismatched key or certificate.** For remote keys that require a public certificate file, ensure its public key matches the signing key in the service. Check that the key type and digest are permitted by the provider and format. VSIX requires RSA; RPM uses SHA-256 file digests.
- **Timestamp errors.** Confirm the timestamp URL is reachable and accepts your timestamp digest. A package whose format has no RFC 3161 support cannot use a timestamp URL.
- **Legacy signing options.** Clear **Sign Params**, **Sign Template**, and **Azure Trusted Sign File** for SafeSign mode. Use either SafeSign or the advanced Velopack signer.
- **Unsafe paths.** Automatic packaging uses Velopack's Windows command template. Choose staging/output paths and payload names without percent signs, exclamation marks or line breaks, and an application path without shell metacharacters.
- **Standalone copies.** Select a destination that does not exist yet. Already-signed source files are copied unchanged. A signing failure or cancellation leaves the original intact.

The file provider has been exercised locally using a temporary certificate against packaged EXE and DLL files, generated Setup EXE and MSI, and a separately signed NuGet archive. The release package SHA-256 matched the generated manifest. Live cloud provider authentication, trust and timestamp acceptance depend on your provisioned service and must be validated with your own signing credentials before publishing production installers.

### Application updates and CI

On startup, the application installs or updates global `vpk` to the version defined centrally for its Velopack dependency. Packaging waits for this preparation, failures report a repair command, and a later attempt can retry. This requires a .NET SDK and NuGet access when a tool change is needed. Already matching tools are reused. The background CLI processes opt out of optional telemetry and workload advertising so those requests do not delay startup.

Installed copies check this repository's stable GitHub releases at startup and download available updates through Velopack. The application asks before restarting, warns about unsaved changes, and defers restart while packaging is active. Declining keeps the downloaded update for a later launch. Running from source skips installed-application updates.

Pull requests run the Release build and TUnit suite through `BuildOnly.yml`. Signed releases use the same version for application binaries and Velopack packages. See [CI and signing configuration](docs/CI.md) for the signing runner, required credentials, release tags, and verification steps.

---

Velopack.UI by Chris Pulman. Built to streamline packaging and publishing with Velopack for .Net applications.
