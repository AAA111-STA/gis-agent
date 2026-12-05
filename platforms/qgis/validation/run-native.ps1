param(
    [Parameter(Mandatory = $true)]
    [string] $QgisExe,
    [Parameter(Mandatory = $true)]
    [string] $ModelUrl,
    [Parameter(Mandatory = $true)]
    [string] $ValidationRoot,
    [switch] $Offscreen,
    [switch] $DesktopShell
)

$ErrorActionPreference = 'Stop'
$platform = Split-Path -Parent $PSScriptRoot
$project = Split-Path -Parent (Split-Path -Parent $platform)
$validation = [IO.Path]::GetFullPath($ValidationRoot)
New-Item -ItemType Directory -Path $validation -ErrorAction Stop | Out-Null
$configuration = @{
    GIS_QGIS_SMOKE_ROOT = $validation
    GIS_QGIS_SMOKE_ZIP = (Resolve-Path -LiteralPath (Join-Path $platform 'artifacts/gis_agent_qgis-0.1.1.zip')).Path
    GIS_QGIS_SMOKE_MODEL_URL = $ModelUrl
    GIS_AGENT_RUNTIME_ENTRY = (Resolve-Path -LiteralPath (Join-Path $project 'runtime/index.mjs')).Path
    GIS_AGENT_NODE = (Get-Command node -ErrorAction Stop).Source
    GIS_QGIS_SMOKE_SCRIPT = (Join-Path $PSScriptRoot 'native_smoke.py')
}
$desktopScript = Join-Path $validation 'run_qgis_smoke.py'
$configuration | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $validation 'test-config.json') -Encoding utf8
@(
    'import json, os, site, sys'
    'from pathlib import Path'
    'sys.path[:] = [path for path in sys.path if path != site.getusersitepackages()]'
    ('validation = Path(' + (ConvertTo-Json -InputObject $validation -Compress) + ')')
    '(validation / "desktop-bootstrap.txt").write_text("QGIS executed --code", encoding="utf-8")'
    'configuration = json.loads((validation / "test-config.json").read_text(encoding="utf-8-sig"))'
    'os.environ.update(configuration)'
    'script = Path(configuration["GIS_QGIS_SMOKE_SCRIPT"])'
    'exec(compile(script.read_text(encoding="utf-8"), str(script), "exec"))'
) | Set-Content -LiteralPath $desktopScript -Encoding utf8
$target = (Resolve-Path -LiteralPath $QgisExe).Path
$arguments = @('--nologo', '--noversioncheck', '--hide-browser', '--noplugins',
    '--profiles-path', ('"' + $validation + '"'), '--profile', 'validation',
    '--code', ('"' + $desktopScript + '"'))
if ($DesktopShell) {
    $shell = New-Object -ComObject Shell.Application
    $desktopHandle = 0
    $desktop = $shell.Windows().FindWindowSW(0, 0, 8, [ref]$desktopHandle, 1)
    if (-not $desktop) { throw 'Windows desktop shell is unavailable.' }
    $desktop.Document.Application.ShellExecute($target, ($arguments -join ' '), $validation, 'open', 1)
    [pscustomobject]@{ Report = Join-Path $validation 'report.json'; Launch = 'Windows desktop' }
} else {
    $env:PYTHONNOUSERSITE = '1'
    if ($Offscreen) { $env:QT_QPA_PLATFORM = 'offscreen' }
    $start = @{
        FilePath = $target
        ArgumentList = $arguments
        WorkingDirectory = $validation
        RedirectStandardOutput = Join-Path $validation 'qgis.stdout.log'
        RedirectStandardError = Join-Path $validation 'qgis.stderr.log'
        PassThru = $true
    }
    if ($Offscreen) { $start.WindowStyle = 'Hidden' }
    $qgis = Start-Process @start
    [pscustomobject]@{ QgisProcess = $qgis.Id; Report = Join-Path $validation 'report.json' }
}
