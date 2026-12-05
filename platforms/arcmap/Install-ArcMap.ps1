[CmdletBinding()]
param(
    [string]$LocalAppData = [Environment]::GetFolderPath('LocalApplicationData'),
    [string]$Documents = [Environment]::GetFolderPath('MyDocuments'),
    [string]$DesktopVersion,
    [switch]$SkipRuntime
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Install-Directory.ps1')
. (Join-Path $PSScriptRoot 'ArcMap-Version.ps1')
$DesktopVersion = Resolve-ArcMapVersion $DesktopVersion
$desktopName = 'Desktop' + $DesktopVersion
if (Get-Process ArcMap -ErrorAction SilentlyContinue) {
    throw 'Save your work and close ArcMap before installing GIS Agent.'
}
if (-not [Environment]::Is64BitOperatingSystem) { throw 'This package requires 64-bit Windows.' }
if ([Environment]::OSVersion.Version.Build -lt 17763) { throw 'The embedded terminal requires Windows 10 1809 or newer.' }
function Find-WebViewRuntime {
    @(Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\*', 'HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\*', 'HKCU:\Software\Microsoft\EdgeUpdate\Clients\*' -ErrorAction SilentlyContinue |
        Where-Object { $_.name -eq 'Microsoft Edge WebView2 Runtime' -and $_.pv -and $_.pv -ne '0.0.0.0' })
}
if (-not (Find-WebViewRuntime)) {
    $bootstrapper = Join-Path $PSScriptRoot 'MicrosoftEdgeWebview2Setup.exe'
    $checksum = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SHA256SUMS.txt') | Where-Object { $_.EndsWith('  MicrosoftEdgeWebview2Setup.exe', [StringComparison]::Ordinal) })
    if ($checksum.Count -ne 1 -or $checksum[0].Substring(0,64) -ne (Get-FileHash -LiteralPath $bootstrapper -Algorithm SHA256).Hash) { throw 'WebView2 bootstrapper checksum mismatch.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $bootstrapper
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*Microsoft Corporation*') { throw 'WebView2 bootstrapper signature could not be verified.' }
    Write-Output 'Installing Microsoft Edge WebView2 Runtime; this first-time dependency download requires internet access.'
    $setupProcess = Start-Process -FilePath $bootstrapper -ArgumentList '/silent','/install' -WindowStyle Hidden -PassThru -Wait
    if (-not (Find-WebViewRuntime)) { throw "WebView2 Runtime installation did not complete (exit $($setupProcess.ExitCode)). Install Microsoft Evergreen Runtime and retry." }
}
$addInFiles = @('GisAgent.ArcMap.dll', 'Newtonsoft.Json.dll', 'gp_worker.py', 'dataset_quality.py', 'gis_analytics.py', 'replay_analysis.py', 'ResearchReadWorker.ps1', 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll', 'runtimes/win-x86/native/WebView2Loader.dll')
$newCacheFiles = [System.Collections.Generic.List[string]]::new()
$mutex = [Threading.Mutex]::new($false, 'Local\GISAgent.ArcMapInstall')
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) }
    catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { throw 'An ArcMap installation is already running.' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
# 优先使用与已安装 Desktop 版本匹配的构建，绝不把 10.8 插件装进 10.4。
$package = Join-Path $PSScriptRoot ('addins\' + $DesktopVersion + '\GISAgent-ArcMap.esriAddIn')
if (-not (Test-Path -LiteralPath $package -PathType Leaf)) {
    # 旧版单构建包没有 addins 目录，才允许回退到根目录副本；多版本包必须严格匹配。
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'addins')) {
        throw "安装包不包含 ArcMap $DesktopVersion 的插件构建，请使用与已安装版本匹配的安装包。"
    }
    $package = Join-Path $PSScriptRoot 'GISAgent-ArcMap.esriAddIn'
}
$packageRoot = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')
$packageRelative = ([IO.Path]::GetFullPath($package)).Substring($packageRoot.Length + 1).Replace('\', '/')
foreach ($relative in @($packageRelative, 'GisAgent.Raster.win-x64.zip')) {
    $file = Join-Path $packageRoot ($relative.Replace('/', '\'))
    $lines = @(Get-Content -LiteralPath (Join-Path $packageRoot 'SHA256SUMS.txt') |
        Where-Object { $_.EndsWith('  ' + $relative, [StringComparison]::Ordinal) })
    if ($lines.Count -ne 1 -or $lines[0].Substring(0, 64) -ne
        (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash) {
        throw "Package checksum mismatch: $relative"
    }
}
$identifier = '{cc5e884f-c5b7-4dad-95fb-47c0eca9d83a}'
$addins = Join-Path ([IO.Path]::GetFullPath($Documents)) "ArcGIS\AddIns\$desktopName\$identifier"
$desktop = Join-Path ([IO.Path]::GetFullPath($LocalAppData)) "ESRI\$desktopName"

# Expand through the physical Desktop cache when that profile is redirected.
$desktopItem = Get-Item -LiteralPath $desktop -Force -ErrorAction SilentlyContinue
if ($desktopItem -and $desktopItem.LinkType -eq 'Junction') {
    $desktop = @($desktopItem.Target)[0]
}
# Keep ArcMap's portable components on the same physical host volume as
# its loaded add-in. Some hosts cannot see the normal profile directory.
if (-not $SkipRuntime) {
    & (Join-Path $PSScriptRoot 'Runtime-Setup.ps1') -Action Install -LocalAppData $desktop
}
$root = Join-Path ([IO.Path]::GetFullPath($desktop)) 'GISAgent'
$staging = Join-Path $root ('.arcmap-' + [Guid]::NewGuid().ToString('N'))
$raster = Join-Path $root 'raster'
# Preserve existing ArcMap configuration, including DPAPI-encrypted secrets.
$legacySettings = Join-Path ([IO.Path]::GetFullPath($LocalAppData)) 'GIS Agent'
$newSettings = Join-Path $root 'settings'
foreach ($scope in @('arcmap-model.json','arcmap-models.json','ArcMap')) {
    $old = Join-Path $legacySettings $scope
    if (Test-Path -LiteralPath $old) {
        $files = if ((Get-Item -LiteralPath $old).PSIsContainer) { @(Get-ChildItem -LiteralPath $old -File -Recurse) } else { @(Get-Item -LiteralPath $old) }
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($legacySettings.Length).TrimStart('\')
            $target = Join-Path $newSettings $relative
            if (-not (Test-Path -LiteralPath $target)) {
                New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
                [IO.File]::WriteAllBytes($target, [IO.File]::ReadAllBytes($file.FullName))
            }
        }
    }
}
$cache = Join-Path $desktop "AssemblyCache\$identifier"
New-Item -ItemType Directory -Path $staging, $addins, $cache -Force | Out-Null
$rasterMoved = $false
$newRasterInstalled = $false
$canClean = $true
try {
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $PSScriptRoot 'GisAgent.Raster.win-x64.zip'), $staging)
    if (Test-Path -LiteralPath $raster) {
        $record = Join-Path $raster 'gis-agent-runtime-install.json'
        $identity = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
        if ($identity.product -ne 'GIS Agent' -or $identity.component -ne 'raster') {
            throw "The existing raster directory belongs to another installation: $raster"
        }
        Move-InstallDirectory $raster (Join-Path $staging 'previous-raster')
        $rasterMoved = $true
    }
    Move-InstallDirectory (Join-Path $staging 'raster') $raster
    $newRasterInstalled = $true
    & (Join-Path $raster 'python.exe') -c 'import rasterio,pypdf; print(rasterio.__version__,rasterio.__gdal_version__,pypdf.__version__)'
    if ($LASTEXITCODE -ne 0) { throw 'The bundled raster engine failed its startup check.' }

    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($filename in $addInFiles) {
            $entry = $zip.GetEntry("Install/$filename")
            if (-not $entry) { throw "Missing add-in file: $filename" }
            $path = Join-Path $cache $filename
            $backup = Join-Path $staging ($filename + '.previous')
            New-Item -ItemType Directory -Path (Split-Path $path -Parent), (Split-Path $backup -Parent) -Force | Out-Null
            if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $backup }
            else { $newCacheFiles.Add($path) }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $path, $true)
        }
    } finally { $zip.Dispose() }
    Copy-Item -LiteralPath $package -Destination (Join-Path $addins 'GisAgent.ArcMap.esriAddIn') -Force
    if ([IO.Path]::GetFullPath($LocalAppData).TrimEnd('\') -eq [Environment]::GetFolderPath('LocalApplicationData').TrimEnd('\')) {
        [Microsoft.Win32.Registry]::SetValue('HKEY_CURRENT_USER\Software\GISAgent\ArcMap', 'InstallRoot', $root)
        [Microsoft.Win32.Registry]::SetValue('HKEY_CURRENT_USER\Software\GISAgent\ArcMap', 'DesktopVersion', $DesktopVersion)
        $linkScript = Join-Path $root 'Open-GISAgentLink.ps1'
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Open-GISAgentLink.ps1') -Destination $linkScript -Force
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ArcMap-Version.ps1') -Destination (Join-Path $root 'ArcMap-Version.ps1') -Force
        $protocol = 'HKEY_CURRENT_USER\Software\Classes\gis-agent-arcmap'
        $existingOwner = [Microsoft.Win32.Registry]::GetValue($protocol, 'GISAgentOwner', $null)
        $existingCommand = [Microsoft.Win32.Registry]::GetValue($protocol + '\shell\open\command', '', $null)
        if ($existingCommand -and -not $existingOwner) { Write-Warning 'The gis-agent-arcmap protocol belongs to another application. Local chat links were not registered.' }
        else {
            $powerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
            [Microsoft.Win32.Registry]::SetValue($protocol, '', 'URL:GIS Agent ArcMap chat')
            [Microsoft.Win32.Registry]::SetValue($protocol, 'URL Protocol', '')
            [Microsoft.Win32.Registry]::SetValue($protocol, 'GISAgentOwner', $root)
            [Microsoft.Win32.Registry]::SetValue($protocol + '\shell\open\command', '', ('"' + $powerShell + '" -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $linkScript + '" -Uri "%1"'))
        }
    }
    Write-Output "Installed Monster Hero GIS Agent for ArcMap $DesktopVersion. Open ArcMap, then choose Monster Hero GIS Agent from its top menu."
} catch {
    $canClean = $false
    foreach ($newFile in $newCacheFiles) { if (Test-Path -LiteralPath $newFile) { Remove-Item -LiteralPath $newFile -Force } }
    foreach ($filename in $addInFiles) {
        $backup = Join-Path $staging ($filename + '.previous')
        if (Test-Path -LiteralPath $backup) {
            Copy-Item -LiteralPath $backup -Destination (Join-Path $cache $filename) -Force
        }
    }
    if ($newRasterInstalled -and (Test-Path -LiteralPath $raster)) {
        Move-InstallDirectory $raster (Join-Path $staging 'failed-raster')
    }
    if ($rasterMoved) {
        Move-InstallDirectory (Join-Path $staging 'previous-raster') $raster
    }
    $canClean = $true
    throw
} finally {
    $verified = [IO.Path]::GetFullPath($staging)
    if ($canClean -and $verified.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path $verified -Leaf).StartsWith('.arcmap-')) {
        Remove-Item -LiteralPath $verified -Recurse -Force
    }
}
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
