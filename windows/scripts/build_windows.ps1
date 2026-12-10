param(
    [string]$Version = "0.9.9.0",
    [switch]$SkipOpenVpnFetch,
    [switch]$SkipSmokeTest
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$winRoot = Split-Path -Parent $scriptDir
$distRoot = Join-Path $winRoot "dist"
$pubDir = Join-Path $distRoot "MinabOpenVPN-v$Version-win-x64"
$zipPath = Join-Path $distRoot "Minab-Windows-Beta-v$Version-x64.zip"

Write-Host "1/6 Syncing Android assets -> Windows WebUI..."
python (Join-Path $scriptDir "sync_assets.py")
if ($LASTEXITCODE -ne 0) { throw "sync_assets.py failed" }

if (-not $SkipOpenVpnFetch) {
    Write-Host "2/6 Ensuring bundled OpenVPN 2.6.23 + Wintun + WinDivert 2.2.2 binaries..."
    powershell -ExecutionPolicy Bypass -File (Join-Path $scriptDir "fetch_openvpn.ps1")
    if ($LASTEXITCODE -ne 0) { throw "fetch_openvpn.ps1 failed" }
    powershell -ExecutionPolicy Bypass -File (Join-Path $scriptDir "fetch_windivert.ps1")
    if ($LASTEXITCODE -ne 0) { throw "fetch_windivert.ps1 failed" }
}

Write-Host "3/6 Running xUnit tests..."
dotnet test (Join-Path $winRoot "MinabOpenVPN.Tests\MinabOpenVPN.Tests.csproj") -c Release -p:NuGetAudit=false -p:RestoreIgnoreFailedSources=true
if ($LASTEXITCODE -ne 0) { throw "Unit tests failed" }

Write-Host "4/6 Publishing self-contained win-x64 release..."
if (Test-Path $pubDir) { Remove-Item -Path $pubDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $pubDir | Out-Null
dotnet publish (Join-Path $winRoot "MinabOpenVPN.csproj") -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:EnableSingleFileAnalyzer=false -p:NuGetAudit=false -p:RestoreIgnoreFailedSources=true -p:DebugType=none -p:DebugSymbols=false -o $pubDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Write-Host "5/6 Bundling OpenVPN + WinDivert engines & running WebView2 smoke test..."
$ovpnTarget = Join-Path $pubDir "openvpn"
New-Item -ItemType Directory -Force -Path $ovpnTarget | Out-Null
Copy-Item -Path (Join-Path $winRoot "openvpn-bin\*") -Destination $ovpnTarget -Force

$wdSrc = Join-Path $winRoot "windivert-bin"
if (Test-Path $wdSrc) {
    $wdTarget = Join-Path $pubDir "windivert"
    New-Item -ItemType Directory -Force -Path $wdTarget | Out-Null
    Copy-Item -Path (Join-Path $wdSrc "*") -Destination $wdTarget -Force
}

@"
Minab OpenVPN Windows Beta v$Version (x64)
=============================================
1. Double-click MinabOpenVPN.exe to run (no installer needed).
2. Creating the Wintun VPN tunnel (and Per-App WinDivert split tunneling) requires Administrator permission (UAC prompt on Connect/Real Test).
3. Your profiles, groups, and diagnostics stay stored locally in %AppData%\MinabOpenVPN
   (or next to MinabOpenVPN.exe inside .\data\ if you create an empty file named portable.txt).
4. Bundled engines: OpenVPN 2.6.23 + Wintun 0.14.1 (OpenSSL 3.6.5) + WinDivert 2.2.2 (signed).
"@ | Set-Content -Path (Join-Path $pubDir "README.txt") -Encoding UTF8

if (-not $SkipSmokeTest) {
    $exePath = Join-Path $pubDir "MinabOpenVPN.exe"
    $smokeProc = Start-Process -FilePath $exePath -ArgumentList "--smoke-test" -Wait -PassThru
    if ($smokeProc.ExitCode -ne 0) {
        throw "MinabOpenVPN.exe --smoke-test failed with exit code $($smokeProc.ExitCode)"
    }
    Write-Host "Smoke test PASSED (exit code 0)."
} else {
    Write-Host "Skipping interactive WebView2 smoke test (-SkipSmokeTest)."
}

Write-Host "6/6 Packaging $zipPath..."
if (Test-Path $zipPath) { Remove-Item -Path $zipPath -Force }
Compress-Archive -Path "$pubDir\*" -DestinationPath $zipPath -CompressionLevel Optimal
Get-Item $zipPath | Select-Object Name, Length
