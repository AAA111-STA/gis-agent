# 构建单文件 GIS 插件安装程序：编译引导程序，并把发行组件追加到 exe 尾部。
$ErrorActionPreference = 'Stop'
$version = '0.11.1'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$delivery = Join-Path $root "platforms\arcmap\out\GISAgent-ArcMap-$version-Windows-x64"
$output = Join-Path $root "platforms\arcmap\out\GISAgent-Setup-$version.exe"
$setupSource = Join-Path $PSScriptRoot 'Setup.cs'
$stage = Join-Path ([IO.Path]::GetTempPath()) "mh-setup-payload-$version"
$payload = Join-Path ([IO.Path]::GetTempPath()) "mh-setup-payload-$version.zip"
$bootstrap = Join-Path $PSScriptRoot "bootstrap-$version.exe"

if (-not (Test-Path $delivery)) { throw "Delivery folder not found: $delivery" }
if (Test-Path $stage) { [IO.Directory]::Delete($stage, $true) }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

# 出售版本只携带运行所需文件，不包含源码压缩包与内部开发文档。
$files = @(
    'GISAgent-ArcMap.esriAddIn',
    'addins.json',
    'GISAgent-Runtime-win-x64.zip',
    'GisAgent.Raster.win-x64.zip',
    'Install-ArcMap.cmd',
    'Install-ArcMap.ps1',
    'Install-Directory.ps1',
    'ArcMap-Version.ps1',
    'Runtime-Setup.ps1',
    'Open-GISAgentLink.ps1',
    'Uninstall-ArcMap.cmd',
    'Uninstall-ArcMap.ps1',
    'SHA256SUMS.txt',
    'MicrosoftEdgeWebview2Setup.exe'
)
foreach ($name in $files) {
    $source = Join-Path $delivery $name
    if (-not (Test-Path $source)) { throw "Missing delivery file: $name" }
    Copy-Item -LiteralPath $source -Destination (Join-Path $stage $name) -Force
}
# 各 Desktop 版本的插件构建必须保持原有目录层级，安装器按版本选取。
$addins = Join-Path $delivery 'addins'
if (-not (Test-Path -LiteralPath $addins)) { throw "Missing delivery folder: $addins" }
Copy-Item -LiteralPath $addins -Destination $stage -Recurse -Force
$manual = Join-Path $root 'docs\安装与使用说明.md'
if (-not (Test-Path $manual)) { throw "Missing manual: $manual" }
Copy-Item -LiteralPath $manual -Destination (Join-Path $stage '安装与使用说明.md') -Force

# 把随包提供的构建版本编译进安装器，界面预检即可判断本机版本是否有匹配构建。
$versions = @((Get-Content -LiteralPath (Join-Path $delivery 'addins.json') -Raw | ConvertFrom-Json).addins.PSObject.Properties.Name)
if ($versions.Count -eq 0) { throw 'addins.json contains no packaged builds' }
$versionsSource = Join-Path ([IO.Path]::GetTempPath()) "mh-setup-versions-$version.cs"
$versionsCode = 'namespace MonsterHero.Setup { internal static class SetupBuildInfo { internal const string PackagedVersions = "' +
    ($versions -join ',') + '"; } }' + "`r`n"
[IO.File]::WriteAllText($versionsSource, $versionsCode, [Text.UTF8Encoding]::new($false))

# 编译 64 位 Windows 引导程序。
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw 'csc.exe not found' }
& $csc /nologo /target:winexe /platform:anycpu /codepage:65001 /optimize+ `
    "/out:$bootstrap" "/win32icon:$PSScriptRoot\GISAgent.ico" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    $setupSource $versionsSource
$compileExit = $LASTEXITCODE
Remove-Item -LiteralPath $versionsSource -Force -ErrorAction SilentlyContinue
if ($compileExit -ne 0) { throw "csc failed with exit code $compileExit" }

if (Test-Path $payload) { Remove-Item -LiteralPath $payload -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload, [IO.Compression.CompressionLevel]::NoCompression, $false)
$payloadLength = (Get-Item -LiteralPath $payload).Length

if (Test-Path $output) { Remove-Item -LiteralPath $output -Force }
$source = [IO.File]::OpenRead($bootstrap)
$target = [IO.File]::Create($output)
try {
    $source.CopyTo($target)
    $payloadStream = [IO.File]::OpenRead($payload)
    try { $payloadStream.CopyTo($target) } finally { $payloadStream.Dispose() }
    $target.Write([BitConverter]::GetBytes([int64]$payloadLength), 0, 8)
    $target.Write([Text.Encoding]::ASCII.GetBytes('MHGIS001'), 0, 8)
} finally {
    $source.Dispose()
    $target.Dispose()
}

$hash = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash
$sizeMb = [math]::Round((Get-Item -LiteralPath $output).Length / 1MB, 1)
Write-Output "SETUP=$output"
Write-Output "SIZE_MB=$sizeMb"
Write-Output "SHA256=$hash"
