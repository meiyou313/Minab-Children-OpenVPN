param(
    [switch]$Force
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$winRoot = Split-Path -Parent $scriptDir
$outDir = Join-Path $winRoot "openvpn-bin"
$ovpnExe = Join-Path $outDir "openvpn.exe"
$wintunDll = Join-Path $outDir "wintun.dll"

if (-not $Force -and (Test-Path $ovpnExe) -and (Test-Path $wintunDll)) {
    Write-Host "OpenVPN binaries already present in $outDir"
    & $ovpnExe --version | Select-Object -First 2
    exit 0
}

$msiUrl = "https://build.openvpn.net/downloads/releases/OpenVPN-2.6.23-I002-amd64.msi"
$wintunUrl = "https://www.wintun.net/builds/wintun-0.14.1.zip"

$tmpRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("minab-ovpn-" + [Guid]::NewGuid().ToString("N"))
$msiPath = Join-Path $tmpRoot "openvpn.msi"
$msiExtractDir = Join-Path $tmpRoot "msi_ext"
$wintunZip = Join-Path $tmpRoot "wintun.zip"
$wintunExtractDir = Join-Path $tmpRoot "wintun_ext"

New-Item -ItemType Directory -Force -Path $tmpRoot, $msiExtractDir, $wintunExtractDir, $outDir | Out-Null

try {
    Write-Host "Downloading OpenVPN 2.6.23-I002-amd64.msi..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $msiUrl -OutFile $msiPath -UseBasicParsing
    if (-not (Test-Path $msiPath)) { throw "Failed to download OpenVPN MSI" }

    Write-Host "Extracting MSI administratively (no system install)..."
    $proc = Start-Process -FilePath "msiexec.exe" -ArgumentList @("/a", "`"$msiPath`"", "/qn", "TARGETDIR=`"$msiExtractDir`"") -Wait -PassThru
    if ($proc.ExitCode -ne 0) {
        throw "msiexec /a failed with exit code $($proc.ExitCode)"
    }

    $foundOvpn = Get-ChildItem -Path $msiExtractDir -Recurse -Filter "openvpn.exe" | Select-Object -First 1
    if (-not $foundOvpn) {
        throw "openvpn.exe not found inside extracted MSI"
    }
    $binSrc = $foundOvpn.Directory.FullName
    Write-Host "Copying OpenVPN binaries from $binSrc to $outDir..."
    Get-ChildItem -Path $binSrc -File | Where-Object {
        $_.Name -eq "openvpn.exe" -or
        $_.Name -eq "openssl.exe" -or
        $_.Extension -eq ".dll"
    } | ForEach-Object {
        Copy-Item -Path $_.FullName -Destination (Join-Path $outDir $_.Name) -Force
    }

    Write-Host "Downloading wintun-0.14.1.zip..."
    Invoke-WebRequest -Uri $wintunUrl -OutFile $wintunZip -UseBasicParsing
    Expand-Archive -Path $wintunZip -DestinationPath $wintunExtractDir -Force
    $foundWintun = Get-ChildItem -Path $wintunExtractDir -Recurse -Filter "wintun.dll" | Where-Object { $_.FullName -match "amd64" } | Select-Object -First 1
    if (-not $foundWintun) {
        throw "amd64 wintun.dll not found inside wintun archive"
    }
    Copy-Item -Path $foundWintun.FullName -Destination $wintunDll -Force

    Write-Host "Verifying openvpn.exe --version..."
    $verOut = & $ovpnExe --version 2>&1
    Write-Host ($verOut | Select-Object -First 3 | Out-String)
    if ($LASTEXITCODE -gt 1) {
        throw "openvpn.exe verification failed with exit code $LASTEXITCODE"
    }
    Write-Host "Bundled OpenVPN binaries ready in $outDir"
}
finally {
    if (Test-Path $tmpRoot) {
        Remove-Item -Path $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
