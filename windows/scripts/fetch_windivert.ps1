param(
    [switch]$Force
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$winRoot = Split-Path -Parent $scriptDir
$outDir = Join-Path $winRoot "windivert-bin"
$dllPath = Join-Path $outDir "WinDivert.dll"
$sysPath = Join-Path $outDir "WinDivert64.sys"

if (-not $Force -and (Test-Path $dllPath) -and (Test-Path $sysPath)) {
    Write-Host "WinDivert 2.2.2 binaries already present in $outDir"
    exit 0
}

$tmpRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("minab-windivert-" + [Guid]::NewGuid().ToString("N"))
$zipPath = Join-Path $tmpRoot "WinDivert-2.2.2-A.zip"
$extDir = Join-Path $tmpRoot "ext"

New-Item -ItemType Directory -Force -Path $tmpRoot, $extDir, $outDir | Out-Null

try {
    Write-Host "Downloading signed WinDivert 2.2.2 (WinDivert-2.2.2-A.zip)..."
    $downloaded = $false
    try {
        gh release download v2.2.2 -R basil00/WinDivert -p "WinDivert-2.2.2-A.zip" -D $tmpRoot 2>&1 | Out-Null
        if ($LASTEXITCODE -eq 0 -and (Test-Path $zipPath)) {
            $downloaded = $true
        }
    } catch { }

    if (-not $downloaded) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri "https://reqrypt.org/download/WinDivert-2.2.2-A.zip" -OutFile $zipPath -UseBasicParsing
    }

    if (-not (Test-Path $zipPath)) {
        throw "Failed to download WinDivert-2.2.2-A.zip"
    }

    Expand-Archive -Path $zipPath -DestinationPath $extDir -Force
    $foundDll = Get-ChildItem -Path $extDir -Recurse -Filter "WinDivert.dll" | Where-Object { $_.FullName -match '\\x64\\' } | Select-Object -First 1
    $foundSys = Get-ChildItem -Path $extDir -Recurse -Filter "WinDivert64.sys" | Where-Object { $_.FullName -match '\\x64\\' } | Select-Object -First 1

    if (-not $foundDll -or -not $foundSys) {
        throw "x64 WinDivert.dll or WinDivert64.sys missing inside archive"
    }

    Copy-Item -Path $foundDll.FullName -Destination $dllPath -Force
    Copy-Item -Path $foundSys.FullName -Destination $sysPath -Force
    Write-Host "Bundled WinDivert 2.2.2 x64 ready in $outDir"
}
finally {
    if (Test-Path $tmpRoot) {
        Remove-Item -Path $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
