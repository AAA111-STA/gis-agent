param(
    [Parameter(Mandatory = $true)]
    [string] $QgisPython,
    [Parameter(Mandatory = $true)]
    [string] $ModelUrl,
    [Parameter(Mandatory = $true)]
    [string] $ValidationRoot
)

$ErrorActionPreference = 'Stop'
$platform = Split-Path -Parent $PSScriptRoot
$project = Split-Path -Parent (Split-Path -Parent $platform)
$env:PYTHONNOUSERSITE = '1'
$env:QT_QPA_PLATFORM = 'offscreen'
$env:GIS_QGIS_SMOKE_ROOT = [IO.Path]::GetFullPath($ValidationRoot)
$env:GIS_QGIS_SMOKE_ZIP = (Resolve-Path -LiteralPath (Join-Path $platform 'artifacts/gis_agent_qgis-0.1.1.zip')).Path
$env:GIS_QGIS_SMOKE_MODEL_URL = $ModelUrl
$env:GIS_AGENT_RUNTIME_ENTRY = (Resolve-Path -LiteralPath (Join-Path $project 'runtime/index.mjs')).Path
$env:GIS_AGENT_NODE = (Get-Command node -ErrorAction Stop).Source
& $QgisPython (Join-Path $PSScriptRoot 'standalone.py')
if ($LASTEXITCODE -ne 0) {
    throw "PyQGIS exited with code $LASTEXITCODE"
}
$report = Get-Content -LiteralPath (Join-Path $env:GIS_QGIS_SMOKE_ROOT 'report.json') -Raw -Encoding UTF8
$report
if (-not (ConvertFrom-Json -InputObject $report).success) {
    exit 1
}
