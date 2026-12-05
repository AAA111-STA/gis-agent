[CmdletBinding()]
param([string]$Uri)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ArcMap-Version.ps1')

function Read-GISAgentChatLink([string]$Value) {
    $link = $null
    $chatId = [Guid]::Empty
    if (-not [Uri]::TryCreate($Value, [UriKind]::Absolute, [ref]$link) -or
        $link.Scheme -ne 'gis-agent-arcmap' -or $link.Host -ne 'chat' -or $link.Query -or $link.Fragment -or
        -not [Guid]::TryParseExact($link.AbsolutePath.Trim('/'), 'N', [ref]$chatId)) {
        throw 'This is not a valid local GIS Agent chat link.'
    }
    $chatId.ToString('N')
}

function Open-GISAgentChatLink([string]$Value) {
    $chatId = Read-GISAgentChatLink $Value
    $settings = if ($env:GIS_AGENT_DATA_DIR) { [IO.Path]::GetFullPath($env:GIS_AGENT_DATA_DIR) } else { Join-Path $PSScriptRoot 'settings' }
    if (-not (Test-Path -LiteralPath (Join-Path $settings "ArcMap\conversations\$chatId.json") -PathType Leaf)) {
        throw 'This chat does not exist in this Windows user profile.'
    }
    $arcMapProcess = Get-Process ArcMap -ErrorAction SilentlyContinue | Sort-Object StartTime -Descending | Select-Object -First 1
    $targetPid = if ($arcMapProcess) { $arcMapProcess.Id } else { $null }
    $queue = Join-Path $settings 'ArcMap\link-requests'
    New-Item -ItemType Directory -Path $queue -Force | Out-Null
    $name = [Guid]::NewGuid().ToString('N')
    $temporary = Join-Path $queue ($name + '.tmp')
    $request = @{uri=$Value; targetPid=$targetPid; createdUtc=[DateTime]::UtcNow.ToString('O')} | ConvertTo-Json -Compress
    [IO.File]::WriteAllText($temporary, $request, [Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $temporary -Destination (Join-Path $queue ($name + '.json'))
    if (-not $arcMapProcess) {
        $desktopVersion = Resolve-GisAgentDesktopVersion
        $install = Get-ArcMapInstallDir $desktopVersion
        $executable = Join-Path $install 'bin\ArcMap.exe'
        if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) { throw "ArcMap $desktopVersion could not be found." }
        # The user explicitly opened a chat link and needs the GIS window.
        Start-Process -FilePath $executable -WindowStyle Normal | Out-Null
    }
}

if ($MyInvocation.InvocationName -ne '.' -and $Uri) {
    try { Open-GISAgentChatLink $Uri }
    catch { Add-Type -AssemblyName System.Windows.Forms; [Windows.Forms.MessageBox]::Show($_.Exception.Message, 'GIS Agent chat link') | Out-Null; exit 1 }
}
