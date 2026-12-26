[CmdletBinding()]
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "windows/KorvoSoundPad/KorvoSoundPad.csproj"
$publish = Join-Path $PSScriptRoot "output/publish"
$outputDir = Join-Path $PSScriptRoot "output"

if (Test-Path $publish) {
    Remove-Item $publish -Recurse -Force
}

dotnet publish $project `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained true `
    --output $publish `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=false `
    -p:DebugType=none `
    -p:DebugSymbols=false

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$bundledDlls = @(Get-ChildItem -Path $publish -Filter "*.dll" -File)
if (-not (Test-Path (Join-Path $publish "KorvoSoundPad.exe")) -or $bundledDlls.Count -eq 0) {
    throw "Publish output must contain KorvoSoundPad.exe and native DLLs side by side in $publish"
}

$compiler = @(
    (Join-Path $root "tools/toolsinnosetup/tools/ISCC.exe"),
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles}\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

if (-not $compiler) {
    throw "Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php and rerun this script."
}

& $compiler (Join-Path $PSScriptRoot "KorvoSoundPad.iss")
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup failed with exit code $LASTEXITCODE"
}

$installer = Get-ChildItem -Path $outputDir -Filter "KorvoSoundPad-Setup-*.exe" -File |
    Sort-Object LastWriteTimeUtc -Descending |
    Select-Object -First 1
if (-not $installer) {
    throw "Inno Setup reported success but no installer was found in $outputDir"
}

$hash = (Get-FileHash -Algorithm SHA256 -Path $installer.FullName).Hash.ToLowerInvariant()
$hashFile = "$($installer.FullName).sha256"
[System.IO.File]::WriteAllText($hashFile, "$hash  $($installer.Name)`n", [System.Text.Encoding]::ASCII)

$signature = Get-AuthenticodeSignature -FilePath $installer.FullName
if ($signature.Status -eq [System.Management.Automation.SignatureStatus]::Valid) {
    Write-Host "Installer Authenticode signature: Valid ($($signature.SignerCertificate.Subject))"
} else {
    Write-Warning "Installer is not code-signed (Authenticode status: $($signature.Status)); SmartScreen may warn. Verify the SHA256 file from a trusted channel."
}

Write-Host "Installer created: $($installer.FullName)"
Write-Host "SHA256 ($hashFile): $hash"
