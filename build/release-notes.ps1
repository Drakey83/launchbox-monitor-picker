<#
.SYNOPSIS
  Prints the CHANGELOG.md section for one version (used as GitHub Release notes).
#>
param([Parameter(Mandatory)] [string] $Version)

$changelog = Get-Content (Join-Path (Split-Path -Parent $PSScriptRoot) 'CHANGELOG.md') -Raw
$pattern = "(?ms)^## \[$([regex]::Escape($Version))\][^\n]*\n(.*?)(?=^## \[|\z)"
$match = [regex]::Match($changelog, $pattern)
if ($match.Success) { $match.Groups[1].Value.Trim() } else { "Release $Version" }
