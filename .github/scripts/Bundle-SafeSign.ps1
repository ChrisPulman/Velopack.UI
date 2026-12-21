param([Parameter(Mandatory)][string] $PublishDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Upstream v1.5.0 win-x64 release asset digest, recorded by GitHub releases API.
$archive = Join-Path ([IO.Path]::GetTempPath()) ("safesign-" + [guid]::NewGuid().ToString('N') + '.zip')
try {
    Invoke-WebRequest 'https://github.com/glennawatson/SafeSign/releases/download/v1.5.0/safesign-1.5.0-win-x64.zip' -OutFile $archive
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne '2211655DC40DFB35BB329EF212638DB987E4D400BE3A6D964323508B63D4FF5B') {
        throw 'SafeSign release archive SHA256 mismatch.'
    }
    $destination = Join-Path $PublishDirectory 'tools/SafeSign'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entry = $zip.GetEntry('win-x64/SafeSign.exe')
        if ($null -eq $entry) { throw 'SafeSign executable missing from release archive.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $destination 'SafeSign.exe'), $true)
    } finally { $zip.Dispose() }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SafeSign-LICENSE.txt') -Destination (Join-Path $destination 'LICENSE.txt')
} finally {
    Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
}
