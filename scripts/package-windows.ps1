#Requires -Version 5.1
param(
    [string]$Version = "0.1.0",
    [string]$Runtime = "win-x64",
    [string]$OutputDir = "artifacts\windows"
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistDir = Join-Path $RepoRoot $OutputDir
$DesktopPublish = Join-Path $DistDir "desktop"
$NodePublish = Join-Path $DistDir "node"
$PortableZip = Join-Path $DistDir "ManagerProfile-$Version-$Runtime-portable.zip"
$IssFile = Join-Path $RepoRoot "packaging\windows\installer.iss"

Write-Host "==> Publishing ManagerProfile.Desktop ($Runtime, self-contained, Release)..."
New-Item -ItemType Directory -Force -Path $DesktopPublish | Out-Null
dotnet publish (Join-Path $RepoRoot "src\ManagerProfile.Desktop\ManagerProfile.Desktop.csproj") `
    -c Release -r $Runtime --self-contained true `
    -p:Version=$Version -p:PublishSingleFile=false -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $DesktopPublish

Write-Host "==> Publishing ManagerProfile.Node ($Runtime, self-contained, Release)..."
New-Item -ItemType Directory -Force -Path $NodePublish | Out-Null
dotnet publish (Join-Path $RepoRoot "src\ManagerProfile.Node\ManagerProfile.Node.csproj") `
    -c Release -r $Runtime --self-contained true `
    -p:Version=$Version `
    -o $NodePublish

Write-Host "==> Creating Portable ZIP: $PortableZip"
if (Test-Path $PortableZip) { Remove-Item $PortableZip -Force }
Compress-Archive -Path "$DesktopPublish\*" -DestinationPath $PortableZip -CompressionLevel Optimal

$Iscc = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
if (-not $Iscc) {
    $DefaultIscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
    if (Test-Path $DefaultIscc) { $Iscc = @{ Source = $DefaultIscc } }
}

if ($Iscc) {
    Write-Host "==> Building Inno Setup installer (.exe)..."
    & $Iscc.Source "/DAppVersion=$Version" "/DPublishDir=$DesktopPublish" "/DNodeDir=$NodePublish" "/DOutputDir=$DistDir" $IssFile
} else {
    Write-Warning "Inno Setup (ISCC.exe) not found. Portable ZIP created; install Inno Setup 6 to build .exe installer."
}

Write-Host "==> Done! Artifacts in $DistDir"
