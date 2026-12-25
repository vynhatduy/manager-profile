#Requires -Version 5.1
param(
    [string]$Version = "",
    [string]$Runtime = "win-x64",
    [string]$OutputDir = "dist\release",
    [switch]$RequireInstaller
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$PropsFile = Join-Path $RepoRoot "Directory.Build.props"

if ([string]::IsNullOrWhiteSpace($Version)) {
    if (Test-Path $PropsFile) {
        [xml]$PropsXml = Get-Content -Path $PropsFile -Raw
        $Version = ($PropsXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
    }
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = "1.0.0"
    }
}

$Version = $Version.Trim().TrimStart('v')
if ($Version -notmatch '^\d+\.\d+\.\d+([.-][0-9A-Za-z.-]+)?$') {
    throw "Invalid SemVer version '$Version' (expected e.g. 1.0.0 or 1.0.0-beta.1)"
}

$DistDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $RepoRoot $OutputDir }
$StagingRoot = Join-Path $RepoRoot "dist\staging"
$StagingDir = Join-Path $StagingRoot $Runtime
$DesktopPublish = Join-Path $StagingDir "desktop"
$NodePublish = Join-Path $StagingDir "node"
$PortableStaging = Join-Path $StagingDir "portable"
$ReadmePath = Join-Path $RepoRoot "README.vi.md"
$IconPath = Join-Path $RepoRoot "src\ManagerProfile.Desktop\Assets\icon.ico"
$PortableZip = Join-Path $DistDir "ManagerProfile-v$Version-$Runtime-portable.zip"
$IssFile = Join-Path $RepoRoot "packaging\windows\installer.iss"

foreach ($RequiredPath in @($ReadmePath, $IconPath, $IssFile)) {
    if (-not (Test-Path $RequiredPath)) {
        throw "Required packaging file not found: $RequiredPath"
    }
}

try {
    if (Test-Path $StagingDir) { Remove-Item $StagingDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $DistDir, $DesktopPublish, $NodePublish, (Join-Path $PortableStaging "desktop"), (Join-Path $PortableStaging "node") | Out-Null

    Write-Host "==> Publishing ManagerProfile.Desktop ($Runtime, self-contained, Release, v$Version)..."
    dotnet publish (Join-Path $RepoRoot "src\ManagerProfile.Desktop\ManagerProfile.Desktop.csproj") `
        -c Release -r $Runtime --self-contained true `
        -p:Version=$Version `
        -p:PublishSingleFile=false `
        -p:PublishReadyToRun=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $DesktopPublish
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish ManagerProfile.Desktop failed with exit code $LASTEXITCODE"
    }

    Write-Host "==> Publishing ManagerProfile.Node ($Runtime, self-contained, Release, v$Version)..."
    dotnet publish (Join-Path $RepoRoot "src\ManagerProfile.Node\ManagerProfile.Node.csproj") `
        -c Release -r $Runtime --self-contained true `
        -p:Version=$Version `
        -p:PublishSingleFile=false `
        -p:PublishReadyToRun=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $NodePublish
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish ManagerProfile.Node failed with exit code $LASTEXITCODE"
    }

    Write-Host "==> Staging Portable ZIP bundle (desktop + node + README.vi.md)..."
    Copy-Item -Path (Join-Path $DesktopPublish "*") -Destination (Join-Path $PortableStaging "desktop") -Recurse -Force
    Copy-Item -Path (Join-Path $NodePublish "*") -Destination (Join-Path $PortableStaging "node") -Recurse -Force
    Copy-Item -Path $ReadmePath -Destination (Join-Path $PortableStaging "README.vi.md") -Force

    Write-Host "==> Creating Portable ZIP: $PortableZip"
    if (Test-Path $PortableZip) { Remove-Item $PortableZip -Force }
    Compress-Archive -Path (Join-Path $PortableStaging "*") -DestinationPath $PortableZip -CompressionLevel Optimal

    $Iscc = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if (-not $Iscc) {
        $DefaultIscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
        if (Test-Path $DefaultIscc) { $Iscc = @{ Source = $DefaultIscc } }
    }

    if ($Iscc) {
        Write-Host "==> Building Inno Setup installer (.exe)..."
        & $Iscc.Source `
            "/DAppVersion=$Version" `
            "/DPublishDir=$DesktopPublish" `
            "/DNodeDir=$NodePublish" `
            "/DReadmePath=$ReadmePath" `
            "/DIconPath=$IconPath" `
            "/DOutputDir=$DistDir" `
            $IssFile
        if ($LASTEXITCODE -ne 0) {
            throw "Inno Setup (ISCC.exe) failed with exit code $LASTEXITCODE"
        }
    } elseif ($RequireInstaller) {
        throw "Inno Setup (ISCC.exe) is required but was not found on this machine."
    } else {
        Write-Warning "Inno Setup (ISCC.exe) not found. Portable ZIP created; install Inno Setup 6 to build .exe installer."
    }

    Write-Host "==> Done! Windows artifacts in $DistDir"
} finally {
    if (Test-Path $StagingDir) { Remove-Item $StagingDir -Recurse -Force }
    if ((Test-Path $StagingRoot) -and -not (Get-ChildItem -Path $StagingRoot -Force)) {
        Remove-Item $StagingRoot -Force
    }
}
