[CmdletBinding()]
param(
    [string]$LocalAppData = [Environment]::GetFolderPath('LocalApplicationData'),
    [string]$Documents = [Environment]::GetFolderPath('MyDocuments'),
    [string]$DesktopVersion,
    [switch]$RemoveRuntime
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ArcMap-Version.ps1')
$DesktopVersion = Resolve-GisAgentDesktopVersion $DesktopVersion
$desktopName = 'Desktop' + $DesktopVersion
if (Get-Process ArcMap -ErrorAction SilentlyContinue) { throw 'Save your work and close ArcMap first.' }
$mutex = [Threading.Mutex]::new($false, 'Local\GISAgent.ArcMapInstall')
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) }
    catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { throw 'An ArcMap installation is already running.' }

$identifier = '{cc5e884f-c5b7-4dad-95fb-47c0eca9d83a}'
$addins = Join-Path ([IO.Path]::GetFullPath($Documents)) "ArcGIS\AddIns\$desktopName\$identifier"
$desktop = Join-Path ([IO.Path]::GetFullPath($LocalAppData)) "ESRI\$desktopName"
$desktopItem = Get-Item -LiteralPath $desktop -Force -ErrorAction SilentlyContinue
if ($desktopItem -and $desktopItem.LinkType -eq 'Junction') { $desktop = @($desktopItem.Target)[0] }
$root = Join-Path ([IO.Path]::GetFullPath($desktop)) 'GISAgent'
$cache = Join-Path $desktop "AssemblyCache\$identifier"

foreach ($filename in @('GisAgent.ArcMap.dll', 'Newtonsoft.Json.dll', 'gp_worker.py', 'dataset_quality.py', 'gis_analytics.py', 'replay_analysis.py', 'ResearchReadWorker.ps1', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll', 'runtimes/win-x86/native/WebView2Loader.dll')) {
    $path = Join-Path $cache $filename
    if (Test-Path -LiteralPath $path -PathType Leaf) { Remove-Item -LiteralPath $path -Force }
}
foreach ($relative in @('runtimes/win-x86/native', 'runtimes/win-x86', 'runtimes')) {
    $directory = Join-Path $cache $relative
    if ((Test-Path -LiteralPath $directory -PathType Container) -and
        -not (Get-ChildItem -LiteralPath $directory -Force | Select-Object -First 1)) { [IO.Directory]::Delete($directory, $false) }
}
$package = Join-Path $addins 'GisAgent.ArcMap.esriAddIn'
if (Test-Path -LiteralPath $package -PathType Leaf) { Remove-Item -LiteralPath $package -Force }
foreach ($directory in @($cache, $addins)) {
    if ((Test-Path -LiteralPath $directory -PathType Container) -and
        -not (Get-ChildItem -LiteralPath $directory -Force | Select-Object -First 1)) {
        [IO.Directory]::Delete($directory, $false)
    }
}
$raster = Join-Path $root 'raster'
if (Test-Path -LiteralPath $raster) {
    $item = Get-Item -LiteralPath $raster -Force
    $identity = Get-Content -LiteralPath (Join-Path $raster 'gis-agent-runtime-install.json') -Raw | ConvertFrom-Json
    if ($item.Parent.FullName -ne $root -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $identity.product -ne 'GIS Agent' -or $identity.component -ne 'raster' -or
        (Get-ChildItem -LiteralPath $raster -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1)) {
        throw 'Refusing to remove an unrecognized raster component.'
    }
    Remove-Item -LiteralPath $raster -Recurse -Force
}
if ($RemoveRuntime) {
    & (Join-Path $PSScriptRoot 'Runtime-Setup.ps1') -Action Uninstall -LocalAppData $desktop
    $installedRoot = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\GISAgent\ArcMap', 'InstallRoot', $null)
    if ($installedRoot -eq $root) {
        Remove-ItemProperty -LiteralPath 'HKCU:\Software\GISAgent\ArcMap' -Name 'InstallRoot' -ErrorAction SilentlyContinue
        Remove-ItemProperty -LiteralPath 'HKCU:\Software\GISAgent\ArcMap' -Name 'DesktopVersion' -ErrorAction SilentlyContinue
    }
}
# 移除“应用和功能”里的卸载项，避免用户看到已失效的条目。
Remove-Item -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MonsterHeroGISAgent' -Recurse -Force -ErrorAction SilentlyContinue
Write-Output 'Removed GIS Agent for ArcMap. Model settings and research data were preserved.'
if ([Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\Classes\gis-agent-arcmap', 'GISAgentOwner', $null) -eq $root) {
    Remove-Item -LiteralPath 'HKCU:\Software\Classes\gis-agent-arcmap' -Recurse -Force
    $linkScript = Join-Path $root 'Open-GISAgentLink.ps1'; if (Test-Path -LiteralPath $linkScript -PathType Leaf) { Remove-Item -LiteralPath $linkScript -Force }
    $versionScript = Join-Path $root 'ArcMap-Version.ps1'; if (Test-Path -LiteralPath $versionScript -PathType Leaf) { Remove-Item -LiteralPath $versionScript -Force }
}
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
