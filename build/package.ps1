<#
.SYNOPSIS
  Publishes the app (self-contained, win-x64) and builds the portable zip and the Inno Setup installer.

.EXAMPLE
  ./build/package.ps1 -Version 1.0.0
  ./build/package.ps1 -Version 1.0.0 -SkipInstaller   # portable zip only (no Inno Setup needed)
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [switch] $SkipInstaller,
    [switch] $InstallInnoSetup
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish'

& (Join-Path $PSScriptRoot 'native.ps1')
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
New-Item -ItemType Directory -Force $artifacts | Out-Null

Write-Host "Publishing $Version..."
dotnet publish (Join-Path $root 'src/LaunchBoxMonitorPicker.App/LaunchBoxMonitorPicker.App.csproj') `
    -c Release -r win-x64 --self-contained true `
    -p:Version=$Version -p:PublishReadyToRun=false `
    -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

foreach ($file in 'LaunchBoxMonitorPicker.LaunchBoxPlugin.dll', 'LaunchBoxMonitorPicker.PluginRuntime.dll') {
    $plugin = Join-Path $publish "plugin/$file"
    if (-not (Test-Path $plugin)) { throw "Plugin missing from publish output: $plugin" }
}
foreach ($arch in 'x86', 'x64') {
    foreach ($file in 'lbmp_hook.dll', 'lbmp_hookhost.exe') {
        if (-not (Test-Path (Join-Path $publish "hook/$arch/$file"))) { throw "Native hook missing from publish output: hook/$arch/$file" }
    }
}

Copy-Item (Join-Path $root 'LICENSE') $publish
Copy-Item (Join-Path $root 'README.md') $publish

$zip = Join-Path $artifacts "LaunchBoxMonitorPicker-$Version-portable-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip
Write-Host "Portable zip: $zip"

if ($SkipInstaller) { return }

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc -and $InstallInnoSetup) {
    choco install innosetup --no-progress -y | Out-Host
    $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
}

if (-not $iscc -or -not (Test-Path $iscc)) {
    throw 'Inno Setup 6 (ISCC.exe) not found. Install it, pass -InstallInnoSetup, or use -SkipInstaller.'
}

& $iscc "/DAppVersion=$Version" "/DPublishDir=$publish" "/DOutputDir=$artifacts" (Join-Path $root 'installer/LaunchBoxMonitorPicker.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed' }

# sha256sum-format checksums; the in-app updater refuses an installer that does not match.
$sums = Get-ChildItem $artifacts -File | Where-Object { $_.Name -like "LaunchBoxMonitorPicker-$Version-*" } | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
}
Set-Content -Path (Join-Path $artifacts 'SHA256SUMS.txt') -Value $sums -Encoding ascii
Write-Host "Checksums: $(Join-Path $artifacts 'SHA256SUMS.txt')"
Write-Host "Installer: $(Join-Path $artifacts "LaunchBoxMonitorPicker-$Version-setup.exe")"
