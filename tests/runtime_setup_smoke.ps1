param(
    [Parameter(Mandatory)]
    [string] $ReleaseDirectory,
    [Parameter(Mandatory)]
    [string] $TestLocalAppData
)

$ErrorActionPreference = 'Stop'
$release = (Resolve-Path -LiteralPath $ReleaseDirectory).Path
$storage = [IO.Path]::GetFullPath($TestLocalAppData)
if (Test-Path -LiteralPath $storage) {
    throw "Choose a new directory for the test: $storage"
}
$setup = Join-Path $release 'Runtime-Setup.ps1'
$root = Join-Path $storage 'GISAgent'
$settings = Join-Path $root 'ArcGISPro'
$sentinel = Join-Path $settings 'test-sentinel.txt'
New-Item -Path $settings -ItemType Directory -Force | Out-Null
Set-Content -LiteralPath $sentinel -Value 'keep this setting' -Encoding ascii

function Invoke-Setup([string] $Action) {
    & powershell.exe -NoLogo -NoProfile -File $setup -Action $Action -LocalAppData $storage
    if ($LASTEXITCODE -ne 0) { throw "$Action failed with exit code $LASTEXITCODE" }
}

Invoke-Setup 'Install'
$entry = Join-Path $root 'runtime\index.mjs'
$node = Join-Path $root 'node\node.exe'
if (-not (Test-Path -LiteralPath $entry -PathType Leaf)) { throw 'Runtime was not installed.' }
if (-not (Test-Path -LiteralPath $node -PathType Leaf)) { throw 'Node was not installed.' }
$env:GIS_AGENT_TEST_ENTRY = $entry
$releaseManifest = Get-Content -LiteralPath (Join-Path $release 'release-manifest.json') -Raw | ConvertFrom-Json
if ($releaseManifest.pi.sourceCommit) {
    $env:GIS_AGENT_EXPECT_PI_SOURCE_COMMIT = $releaseManifest.pi.sourceCommit
    $vendor = Join-Path $root 'runtime\vendor\pi'
    $links = Get-Content -LiteralPath (Join-Path $root 'runtime\pi-workspace-links.json') -Raw | ConvertFrom-Json
    foreach ($link in $links) {
        $alias = Get-Item -LiteralPath (Join-Path $vendor $link.alias) -Force
        $target = [IO.Path]::GetFullPath((Join-Path $vendor $link.workspace))
        if ($alias.LinkType -ne 'Junction' -or $alias.Target -ne $target) {
            throw "Installed Pi workspace alias does not resolve to $target."
        }
    }
}
& $node --test (Join-Path $PSScriptRoot 'runtime-contract.test.mjs')
if ($LASTEXITCODE -ne 0) { throw 'Installed runtime failed the protocol tests.' }

$installedMarker = Join-Path $root 'runtime\gis-agent-runtime-install.json'
$probe = Join-Path $root 'runtime\test-old-runtime-file.txt'
Set-Content -LiteralPath $probe -Value 'remove this file on upgrade' -Encoding ascii
Invoke-Setup 'Install'
if ((Test-Path -LiteralPath $probe) -or -not (Test-Path -LiteralPath $installedMarker)) {
    throw 'Reinstallation did not replace the managed runtime.'
}

Invoke-Setup 'Uninstall'
Invoke-Setup 'Uninstall'
if ((Test-Path -LiteralPath (Join-Path $root 'runtime')) -or (Test-Path -LiteralPath (Join-Path $root 'node'))) {
    throw 'Uninstall did not remove the managed components.'
}
if ((Get-Content -LiteralPath $sentinel -Raw).Trim() -ne 'keep this setting') {
    throw 'Host settings changed during runtime setup.'
}
Write-Output 'PASS: install, installed runtime, reinstall, uninstall, repeated uninstall and host settings preservation.'
