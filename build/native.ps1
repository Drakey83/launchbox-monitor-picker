<#
.SYNOPSIS
  Builds the native window-creation hook (lbmp_hook.dll) and its host (lbmp_hookhost.exe) for x86 and
  x64 with the MSVC compiler. Output: native/bin/x86 and native/bin/x64. Needs the Visual Studio C++
  build tools (present on GitHub's windows runners).
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root 'native/hook'

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio C++ build tools not found.' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvarsall.bat'

foreach ($arch in 'x86', 'x64') {
    $out = Join-Path $root "native/bin/$arch"
    $obj = Join-Path $root "native/obj/$arch"
    New-Item -ItemType Directory -Force $out, $obj | Out-Null
    $flags = '/nologo /O2 /MT /W4 /WX /GS /guard:cf'
    $cmd = @(
        "`"$vcvars`" $arch >nul",
        "cl $flags /LD /Fo`"$obj\\`" /Fe`"$out\lbmp_hook.dll`" `"$src\lbmp_hook.c`" /link /NOLOGO /DEF:`"$src\lbmp_hook.def`" user32.lib kernel32.lib /guard:cf",
        "cl $flags /Fo`"$obj\\`" /Fe`"$out\lbmp_hookhost.exe`" `"$src\lbmp_hookhost.c`" /link /NOLOGO /SUBSYSTEM:WINDOWS user32.lib kernel32.lib shell32.lib /guard:cf"
    ) -join ' && '
    cmd /c $cmd
    if ($LASTEXITCODE -ne 0) { throw "Native build failed for $arch" }
    Write-Host "Built native hook for $arch -> $out"
}
