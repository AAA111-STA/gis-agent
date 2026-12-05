param(
    [string]$ProDirectory,
    [ValidateSet('Release','Debug')][string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
if (-not $ProDirectory) {
    $ProDirectory = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\ESRI\ArcGISPro').InstallDir
}
$ProDirectory = (Resolve-Path -LiteralPath $ProDirectory).Path
$proExe = Join-Path $ProDirectory 'bin/ArcGISPro.exe'
$hostVersion = (Get-Item -LiteralPath $proExe).VersionInfo.FileVersion
if ($hostVersion -notmatch '^3\.7\.') { throw "This build targets the ArcGIS Pro 3.7 SDK. Installed host: $hostVersion." }

$manifest = Join-Path $PSScriptRoot 'Config.daml'
$schema = Join-Path $ProDirectory 'bin/ArcGIS.Desktop.Framework.xsd'
$settings = [Xml.XmlReaderSettings]::new()
$settings.Schemas.Add('http://schemas.esri.com/DADF/Registry', $schema) | Out-Null
$settings.ValidationType = [Xml.ValidationType]::Schema
$reader = [Xml.XmlReader]::Create($manifest, $settings)
try { while ($reader.Read()) {} } finally { $reader.Dispose() }

$metadata = Join-Path $PSScriptRoot 'obj/ProToolCatalog.json'
$stamp = Join-Path $PSScriptRoot 'obj/ProToolCatalog.version'
$generator = Join-Path $PSScriptRoot 'GenerateToolCatalog.py'
$cachedVersion = if (Test-Path -LiteralPath $stamp) { [IO.File]::ReadAllText($stamp).Trim() }
if (-not (Test-Path -LiteralPath $metadata) -or $cachedVersion -ne $hostVersion -or
    (Get-Item -LiteralPath $generator).LastWriteTimeUtc -gt (Get-Item -LiteralPath $metadata).LastWriteTimeUtc) {
    $python = Join-Path $ProDirectory 'bin/Python/envs/arcgispro-py3/python.exe'
    & $python $generator (Join-Path $ProDirectory "Resources/ArcPy/arcpy") $metadata $hostVersion
    if ($LASTEXITCODE -ne 0) { throw 'ArcPy tool catalog generation failed.' }
    [IO.File]::WriteAllText($stamp, $hostVersion)
}

& dotnet build (Join-Path $PSScriptRoot 'GISAgent.Pro.csproj') --configuration $Configuration "-p:ProDir=$ProDirectory" --nologo
if ($LASTEXITCODE -ne 0) { throw 'ArcGIS Pro add-in compilation failed.' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$artifacts = Join-Path $PSScriptRoot 'artifacts'
[IO.Directory]::CreateDirectory($artifacts) | Out-Null
$package = Join-Path $artifacts 'GISAgent.Pro.esriAddinX'
$temp = Join-Path $artifacts ([Guid]::NewGuid().ToString('N') + '.tmp')
try {
    $zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $dll = Join-Path $PSScriptRoot "bin/$Configuration/net10.0-windows/GISAgent.Pro.dll"
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $manifest, 'Config.daml') | Out-Null
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $dll, 'Install/GISAgent.Pro.dll') | Out-Null
    } finally { $zip.Dispose() }
    [IO.File]::Move($temp, $package, $true)
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
Get-FileHash -LiteralPath $package -Algorithm SHA256
