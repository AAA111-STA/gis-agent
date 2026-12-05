[CmdletBinding()]
param([string]$ArcMapDir, [string]$DesktopVersion, [string]$OutputDirectory, [switch]$NativeSmoke)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ArcMap-Version.ps1')

# 按“已安装的 Desktop 版本”选择参考程序集；默认取本机最高版本。
$installed = Get-InstalledArcMapVersions
if (-not $DesktopVersion) {
    if ($installed.Count -eq 0) { throw '未检测到受支持的 ArcGIS Desktop 10.3–10.8。' }
    $DesktopVersion = @(Get-SortedVersions @($installed.Keys))[0]
}
if (-not $ArcMapDir -and $installed.ContainsKey($DesktopVersion)) { $ArcMapDir = $installed[$DesktopVersion] }
if (-not $ArcMapDir) {
    throw "未检测到 ArcGIS Desktop $DesktopVersion；请先安装该版本，或用 -ArcMapDir 指定包含 bin\ESRI.ArcGIS.Desktop.AddIns.dll 的目录。"
}
$ArcMapDir = $ArcMapDir.TrimEnd('\')
if (-not (Test-Path -LiteralPath (Join-Path $ArcMapDir 'bin\ESRI.ArcGIS.Desktop.AddIns.dll'))) {
    throw "ArcGIS Desktop $DesktopVersion 目录无效：缺少 bin\ESRI.ArcGIS.Desktop.AddIns.dll。"
}
# 每个版本独立输出，避免后续打包把某个版本的构建误当成通用包。
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot "out\versions\$DesktopVersion" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)

$buildOptions = @(
    "-p:ArcMapDir=$ArcMapDir",
    "-p:DesktopVersion=$DesktopVersion",
    '-p:UseSharedCompilation=false'
)
$binary = Join-Path $PSScriptRoot 'bin\Release\net48'
if ($NativeSmoke) {
    $binary = Join-Path $PSScriptRoot 'out\validation\binary'
    $buildOptions += '-p:NativeSmoke=true', "-p:OutputPath=$binary"
}
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'obj\project.assets.json')) {
    $buildOptions += '--no-restore'
}
dotnet build (Join-Path $PSScriptRoot 'GisAgent.ArcMap.csproj') -c Release --no-incremental --disable-build-servers @buildOptions
if ($LASTEXITCODE -ne 0) { throw "ArcMap add-in compilation failed ($LASTEXITCODE)." }

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$temporary = Join-Path $OutputDirectory ([Guid]::NewGuid().ToString('N') + '.zip')
$icon = Join-Path $binary 'agent.png'
$bitmap = [Drawing.Bitmap]::new(16, 16)
$graphics = [Drawing.Graphics]::FromImage($bitmap)
$pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(27, 76, 116), 1.5)
try {
    $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.DrawEllipse($pen, 3, 3, 9, 9)
    $graphics.DrawLine($pen, 0, 7, 15, 7)
    $graphics.DrawLine($pen, 7, 0, 7, 15)
    $bitmap.Save($icon, [Drawing.Imaging.ImageFormat]::Png)
} finally {
    $pen.Dispose()
    $graphics.Dispose()
    $bitmap.Dispose()
}

try {
    $zip = [IO.Compression.ZipFile]::Open($temporary, [IO.Compression.ZipArchiveMode]::Create)
    try {
        # Add-In 的 Target 版本必须与参考程序集一致，否则 ArcMap 会拒绝加载。
        $config = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Config.xml') -Raw
        $config = [regex]::Replace($config, '(<Target name="Desktop" version=")[^"]+(")', ('${1}' + $DesktopVersion + '${2}'))
        $configEntry = $zip.CreateEntry('Config.xml', [IO.Compression.CompressionLevel]::Optimal)
        $configStream = $configEntry.Open()
        try {
            $configBytes = [Text.UTF8Encoding]::new($false).GetBytes($config)
            $configStream.Write($configBytes, 0, $configBytes.Length)
        } finally { $configStream.Dispose() }
        $entries = [ordered]@{
            'Images/agent.png' = $icon
            'Install/GisAgent.ArcMap.dll' = (Join-Path $binary 'GisAgent.ArcMap.dll')
            'Install/Newtonsoft.Json.dll' = (Join-Path $binary 'Newtonsoft.Json.dll')
            'Install/Microsoft.Web.WebView2.Core.dll' = (Join-Path $binary 'Microsoft.Web.WebView2.Core.dll')
            'Install/Microsoft.Web.WebView2.WinForms.dll' = (Join-Path $binary 'Microsoft.Web.WebView2.WinForms.dll')
            'Install/WebView2Loader.dll' = (Join-Path $binary 'runtimes/win-x86/native/WebView2Loader.dll')
            'Install/runtimes/win-x86/native/WebView2Loader.dll' = (Join-Path $binary 'runtimes/win-x86/native/WebView2Loader.dll')
            'Install/gp_worker.py' = (Join-Path $PSScriptRoot 'gp_worker.py')
            'Install/dataset_quality.py' = (Join-Path $PSScriptRoot 'dataset_quality.py')
            'Install/gis_analytics.py' = (Join-Path $PSScriptRoot 'gis_analytics.py')
            'Install/analytics_scientific.py' = (Join-Path $PSScriptRoot 'analytics_scientific.py')
            'Install/analytics_export.py' = (Join-Path $PSScriptRoot 'analytics_export.py')
            'Install/replay_analysis.py' = (Join-Path $PSScriptRoot 'replay_analysis.py')
            'Install/ResearchReadWorker.ps1' = (Join-Path $PSScriptRoot 'ResearchReadWorker.ps1')
            'THIRD_PARTY_NOTICES.md' = (Join-Path $PSScriptRoot 'THIRD_PARTY_NOTICES.md')
            'LICENSES/xterm.txt' = (Join-Path $PSScriptRoot 'terminal-assets/xterm-LICENSE.txt')
            'LICENSES/addon-fit.txt' = (Join-Path $PSScriptRoot 'terminal-assets/addon-fit-LICENSE.txt')
        }
        foreach ($entry in $entries.GetEnumerator()) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $entry.Value, $entry.Key, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    } finally { $zip.Dispose() }
    $destination = Join-Path $OutputDirectory 'GisAgent.ArcMap.esriAddIn'
    Move-Item -LiteralPath $temporary -Destination $destination -Force
    Write-Output "DesktopVersion=$DesktopVersion"
    Write-Output "AddIn=$destination"
    Get-FileHash -LiteralPath $destination -Algorithm SHA256
} finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
}
