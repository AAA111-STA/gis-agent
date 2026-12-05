param([Parameter(Mandatory=$true)][string]$RelativePath)
$ErrorActionPreference='Stop'
$workspace=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$allowed=@('runtime/vendor/pi','runtime/node_modules','runtime/vendor/upstream-harness/deepseek','runtime/vendor/deepseek-harness/packages/llm/llm-pi-ai','runtime/vendor/deepseek-harness/packages/experimental/subagent-oar','runtime/vendor/deepseek-harness/packages/experimental/tool-subagent-oar')
$retiredCache=$RelativePath -match '^runtime/vendor/deepseek-harness/node_modules/\.pnpm/(?:@earendil-works\+pi-[^/\\]+|@botiverse\+oar@[^/\\]+)$'
$retiredRelease=$RelativePath -match '^platforms/arcmap/out/GISAgent-ArcMap-0\.[1-9](?:\.[0-9]+)?(?:-Windows-x64)?(?:\.zip(?:\.sha256)?)?$'
$retiredDefault=$RelativePath -in @('dist/GIS-Agent-ArcMap-Windows-x64','dist/GIS-Agent-ArcMap-Windows-x64.zip','dist/GIS-Agent-ArcMap-Windows-x64.zip.sha256')
if($RelativePath -notin $allowed -and -not $retiredCache -and -not $retiredRelease -and -not $retiredDefault){throw 'Only explicitly retired project-owned trees may be removed.'}
$target=[IO.Path]::GetFullPath((Join-Path $workspace $RelativePath))
if(-not $target.StartsWith($workspace+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Target outside workspace'}
if(-not (Test-Path -LiteralPath $target)){Write-Output 'Already absent';exit 0}
$entry=Get-Item -LiteralPath $target -Force
if($entry.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Retired tree root is a link; inspect it separately'}
$script:files=0;$script:links=0
function Remove-OwnedEntry([IO.FileSystemInfo]$item){
 if(-not $item.FullName.StartsWith($target+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -and $item.FullName -ne $target){throw 'Entry outside verified target'}
 if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){$item.Delete();$script:links++;return}
 if($item -is [IO.DirectoryInfo]){
  foreach($child in $item.EnumerateFileSystemInfos()){Remove-OwnedEntry $child}
  # The directory is now empty: never request recursive or forced deletion.
  $item.Delete($false)
 }else{$item.Delete();$script:files++}
}
Remove-OwnedEntry $entry
[pscustomobject]@{Removed=$target;Files=$files;Links=$links;VerifiedAbsent=(-not (Test-Path -LiteralPath $target))}|ConvertTo-Json
