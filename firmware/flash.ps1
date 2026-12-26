[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Port
)

$ErrorActionPreference = "Stop"
if (-not $env:IDF_PATH) {
    throw "Open an ESP-IDF 6.1 PowerShell environment first so IDF_PATH is set."
}

Push-Location $PSScriptRoot
try {
    idf.py set-target esp32s31
    if ($LASTEXITCODE -ne 0) { throw "idf.py set-target failed" }
    idf.py build
    if ($LASTEXITCODE -ne 0) { throw "idf.py build failed" }
    idf.py -p $Port flash
    if ($LASTEXITCODE -ne 0) { throw "idf.py flash failed" }
}
finally {
    Pop-Location
}
