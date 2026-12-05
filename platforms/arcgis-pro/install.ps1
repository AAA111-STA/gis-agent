param(
    [string]$ProDirectory,
    [string]$Package = (Join-Path $PSScriptRoot 'artifacts/GISAgent.Pro.esriAddinX'),
    [switch]$PrepareAssemblyCache
)
$ErrorActionPreference = 'Stop'
if (-not $ProDirectory) {
    $ProDirectory = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\ESRI\ArcGISPro').InstallDir
}
if (Get-Process ArcGISPro -ErrorAction SilentlyContinue) {
    throw 'Close ArcGIS Pro before installing or upgrading this add-in.'
}
$Package = (Resolve-Path -LiteralPath $Package).Path
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($Package)
try {
    $damlEntry = $zip.GetEntry('Config.daml')
    $dll = $zip.GetEntry('Install/GISAgent.Pro.dll')
    if (-not $damlEntry -or -not $dll) { throw 'GIS Agent Pro package is incomplete.' }
    $reader = [IO.StreamReader]::new($damlEntry.Open())
    try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $id = '{2d1c1b02-29cf-4644-84a3-57bc3930f46a}'
    if ($manifest.ArcGIS.AddInInfo.id -ine $id -or $manifest.ArcGIS.defaultAssembly -ine 'GISAgent.Pro.dll') {
        throw 'This installer supports only the GIS Agent Pro package.'
    }
    $registerExe = Join-Path $ProDirectory 'bin/RegisterAddIn.exe'
    $register = Start-Process -FilePath $registerExe -ArgumentList ('"' + $Package + '" /s') -WindowStyle Hidden -Wait -PassThru
    if ($register.ExitCode -ne 0) { throw "ArcGIS Pro registration failed ($($register.ExitCode))." }

    if ($PrepareAssemblyCache) {
        $parent = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'ESRI/ArcGISPro/AssemblyCache'
        $python = Join-Path $ProDirectory 'bin/Python/envs/arcgispro-py3/python.exe'
        # Resolve directory junctions before creating the private cache folder in relocated profiles.
        $physical = & $python -c 'from pathlib import Path; import sys; print(Path(sys.argv[1]).resolve())' $parent
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($physical)) { throw 'Cannot resolve the ArcGIS Pro assembly cache.' }
        $destination = Join-Path $physical.Trim() $id
        [IO.Directory]::CreateDirectory($destination) | Out-Null
        $temporary = Join-Path $destination ([Guid]::NewGuid().ToString('N') + '.tmp')
        try {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($dll, $temporary)
            [IO.File]::Move($temporary, (Join-Path $destination 'GISAgent.Pro.dll'), $true)
        } finally {
            if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
        }
    }
} finally { $zip.Dispose() }
Write-Host 'GIS Agent Pro was registered. Open ArcGIS Pro and select GIS Agent in the ribbon.'
