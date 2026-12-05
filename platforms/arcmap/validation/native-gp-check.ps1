param([string]$Binary,[string]$Workspace,[string]$Fixtures)
$ErrorActionPreference='Stop'
$report=[ordered]@{scope='actual release DLL private native GP executor in isolated licensed x86 STA; synthetic inputs only';cases=@();passed=$false}
$ao=$null
New-Item -ItemType Directory -Path $Workspace -Force|Out-Null
$env:GIS_AGENT_DATA_DIR=Join-Path $Workspace 'settings'
function Save-Report { $report|ConvertTo-Json -Depth 30|Set-Content -LiteralPath (Join-Path $Workspace 'native-report.json') -Encoding UTF8 }
try {
 $gac='C:/Windows/Microsoft.NET/assembly/GAC_MSIL';$version='v4.0_10.8.0.0__8fc3cc631e44ad86'
 Add-Type -Path "$gac/ESRI.ArcGIS.Version/$version/ESRI.ArcGIS.Version.dll"
 if(-not [ESRI.ArcGIS.RuntimeManager]::Bind([ESRI.ArcGIS.ProductCode]::Desktop)){throw 'Runtime binding failed'}
 Add-Type -Path "$gac/ESRI.ArcGIS.System/$version/ESRI.ArcGIS.System.dll"
 $ao=New-Object ESRI.ArcGIS.esriSystem.AoInitializeClass
 $status=$ao.Initialize([ESRI.ArcGIS.esriSystem.esriLicenseProductCode]::esriLicenseProductCodeAdvanced)
 if($status.ToString() -notin @('esriLicenseCheckedOut','esriLicenseAlreadyInitialized')){throw "License: $status"}
 [Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $Binary) 'Newtonsoft.Json.dll'))|Out-Null
 $assembly=[Reflection.Assembly]::LoadFrom($Binary);$type=$assembly.GetType('GisAgent.ArcMap.ArcMapTools',$true)
 $flags=[Reflection.BindingFlags]'Static,NonPublic';$method=$type.GetMethod('ExecuteNativeGp',$flags)
 $f=(Get-Content -LiteralPath $Fixtures -Raw|ConvertFrom-Json).fixtures
 function Invoke-Gp([string]$Tool,[object[]]$Parameters,[hashtable]$Extra=@{}) {
  $request=@{tool=$Tool;parameters=$Parameters};foreach($key in $Extra.Keys){$request[$key]=$Extra[$key]}
  $start=Get-Date
  try { $json=[Newtonsoft.Json.Linq.JObject]::Parse(($request|ConvertTo-Json -Depth 15 -Compress));$arguments=New-Object object[] 2;$arguments[0]=$json;$arguments[1]=[Threading.CancellationToken]::None
   $result=$method.Invoke($null,$arguments);$value=$result.ToString()|ConvertFrom-Json
   if($value.error){throw $value.error}
   $script:report.cases+=@{tool=$Tool;status='passed';seconds=((Get-Date)-$start).TotalSeconds;request=$request;result=$value};Save-Report;return $value
  } catch {$script:report.cases+=@{tool=$Tool;status='failed';request=$request;error=$_.Exception.ToString()};Save-Report;throw}
 }
 Invoke-Gp 'Buffer_analysis' @($f.points_utm,(Join-Path $Workspace 'buffer.shp'),'100 Meters')|Out-Null
 Invoke-Gp 'Clip_analysis' @($f.points_utm,$f.zone,(Join-Path $Workspace 'clip.shp'))|Out-Null
 Invoke-Gp 'Project_management' @($f.points_utm,(Join-Path $Workspace 'project.shp'),@{wkid=4326})|Out-Null
 $reclass=Join-Path $Workspace 'reclass.tif'
 Invoke-Gp 'Reclassify_sa' @($f.landcover,'Value',@{__gpType='remap_value';rows=@(@(1,1),@(2,2),@(3,3),@(4,4),@(5,5),@(6,6),@(7,6),@(8,6))},$reclass,'DATA')|Out-Null
 Invoke-Gp 'Slope_sa' @($f.dem,(Join-Path $Workspace 'slope.tif'),'DEGREE',1)|Out-Null
 $gdb=Join-Path $Workspace 'native.gdb'
 Invoke-Gp 'CreateFileGDB_management' @($Workspace,'native.gdb')|Out-Null
 Invoke-Gp 'CopyFeatures_management' @($f.points_utm,(Join-Path $gdb 'points'))|Out-Null
 $removed=Invoke-Gp 'Delete_management' @((Join-Path $gdb 'points'))
 if(-not $removed.deletion.verifiedAbsent){throw 'Native geodatabase deletion was not verified'}
 $report.passed=$true
} catch {$report.error=$_.Exception.ToString();exit 1} finally {
 if($ao){try{$ao.Shutdown()|Out-Null}catch{}}
 Save-Report
}
