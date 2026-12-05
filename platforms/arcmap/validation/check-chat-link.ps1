$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../Open-GISAgentLink.ps1')
$chatId = [Guid]::NewGuid().ToString('N')
if ((Read-GISAgentChatLink ('gis-agent-arcmap://chat/' + $chatId)) -ne $chatId) { throw 'Valid chat link did not round-trip.' }
$invalid = @('https://example.com', 'gis-agent-arcmap://chat/../outside?command=bad', 'gis-agent-arcmap://chat/not-a-guid', ('gis-agent-arcmap://other/' + $chatId))
$rejected = 0
foreach ($value in $invalid) { try { Read-GISAgentChatLink $value | Out-Null } catch { $rejected++ } }
if ($rejected -ne $invalid.Count) { throw 'An invalid local chat link was accepted.' }
[PSCustomObject]@{ Passed=$true; ValidLinkRoundTrip=$true; RejectedInvalidUris=$rejected; NoApplicationOpened=$true } | ConvertTo-Json
