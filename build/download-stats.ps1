<#
.SYNOPSIS
  Shows how often each release has been downloaded, from GitHub's own download counters.

.DESCRIPTION
  No telemetry is involved: GitHub counts downloads of release files. Per release:
    Installer   downloads of the setup .exe (manual downloads and in-app updates)
    Portable    downloads of the portable .zip
    Updates     downloads of SHA256SUMS.txt. The in-app updater always fetches it with the installer,
                people downloading by hand rarely do, so this approximates updates done from the app.
  GitHub's counters lag a few minutes behind and include the maintainer's own test downloads.

.EXAMPLE
  ./build/download-stats.ps1
  ./build/download-stats.ps1 -Repository someone/fork
#>
param([string] $Repository = 'Drakey83/launchbox-monitor-picker')

$ErrorActionPreference = 'Stop'
$releases = @()
for ($page = 1; ; $page++) {
    $batch = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases?per_page=100&page=$page" -Headers @{ 'User-Agent' = 'download-stats' }
    if (-not $batch) { break }
    $releases += $batch
}

$rows = foreach ($release in $releases) {
    $count = { param($pattern) ($release.assets | Where-Object name -like $pattern | Measure-Object download_count -Sum).Sum }
    [pscustomobject]@{
        Version   = $release.tag_name
        Published = ([datetime]$release.published_at).ToString('yyyy-MM-dd')
        Type      = if ($release.prerelease) { 'pre-release' } else { 'stable' }
        Installer = [int](& $count '*-setup.exe')
        Portable  = [int](& $count '*-portable-*.zip')
        Updates   = [int](& $count 'SHA256SUMS.txt')
    }
}

$rows | Format-Table -AutoSize
$installer = ($rows | Measure-Object Installer -Sum).Sum
$portable = ($rows | Measure-Object Portable -Sum).Sum
$updates = ($rows | Measure-Object Updates -Sum).Sum
"Total downloads: {0} (installer {1}, portable {2}); about {3} of them were in-app updates." -f ($installer + $portable), $installer, $portable, $updates
