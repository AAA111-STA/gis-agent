param([string]$Binary,[string]$Report)
$ErrorActionPreference='Stop'
$trace=[ordered]@{passed=$false;scope='isolated 32-bit licensed ArcObjects; read-only tool discovery; no ArcMap attachment or data processing';cases=@()}
$ao=$null
try {
 $gac='C:/Windows/Microsoft.NET/assembly/GAC_MSIL'
 Add-Type -Path "$gac/ESRI.ArcGIS.Version/v4.0_10.8.0.0__8fc3cc631e44ad86/ESRI.ArcGIS.Version.dll"
 if(-not [ESRI.ArcGIS.RuntimeManager]::Bind([ESRI.ArcGIS.ProductCode]::Desktop)){throw 'Runtime binding failed'}
 Add-Type -Path "$gac/ESRI.ArcGIS.System/v4.0_10.8.0.0__8fc3cc631e44ad86/ESRI.ArcGIS.System.dll"
 $ao=New-Object ESRI.ArcGIS.esriSystem.AoInitializeClass
 $licensed=$false
 foreach($name in @('esriLicenseProductCodeAdvanced','esriLicenseProductCodeArcInfo','esriLicenseProductCodeStandard','esriLicenseProductCodeBasic')) {
  try { $code=[Enum]::Parse([ESRI.ArcGIS.esriSystem.esriLicenseProductCode],$name); $status=$ao.Initialize($code); if($status.ToString() -in @('esriLicenseCheckedOut','esriLicenseAlreadyInitialized')){$licensed=$true;$trace.licenseProduct=$name;$trace.licenseStatus=$status.ToString();break} } catch {}
 }
 if(-not $licensed){throw 'No ArcObjects license available'}
 [Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $Binary) 'Newtonsoft.Json.dll'))|Out-Null
 $assembly=[Reflection.Assembly]::LoadFrom($Binary)
 $type=$assembly.GetType('GisAgent.ArcMap.ArcMapTools',$true)
 $flags=[Reflection.BindingFlags]'Instance,NonPublic,Public'
 $tools=[Activator]::CreateInstance($type,$flags,$null,[object[]]@($null,$null),$null)
 function Query([string]$method,[string]$json){$arg=[Newtonsoft.Json.Linq.JObject]::Parse($json);$parameters=New-Object object[] 1;$parameters[0]=$arg;$value=$type.GetMethod($method,$flags).Invoke($tools,$parameters);return ($value.ToString()|ConvertFrom-Json)}
 foreach($json in @('{"tool":"Select_analysis","toolbox":"analysis"}','{"tool":"Select_analysis"}','{"tool":"Clip_analysis"}','{"tool":"ProjectRaster_management"}')) {
  $r=Query DescribeTool $json
  if(-not (Test-Path -LiteralPath $r.toolbox) -or $r.parameters.Count -lt 2){throw 'Invalid native tool definition'}
  if($r.licensed -ne $true){throw ("Tool not licensed on first DescribeTool call: " + $r.name)}
  $trace.cases+=@{request=$json;name=$r.name;toolbox=$r.toolbox;parameterNames=@($r.parameters|ForEach-Object {$_.name});licensed=$r.licensed;passed=$true}
 }
 $r=Query FindTools '{"query":"Select features by attribute and write selected records to output shapefile","toolbox":"analysis","limit":10}'
 $trace.search=$r; $trace.licensedAfterDiscovery=(Query DescribeTool '{"tool":"Select_analysis"}').licensed; if('Select_analysis' -notin $r.tools){throw 'Natural query failed to discover Select_analysis'}
 $trace.cases+=@{search=$r;passed=$true}
 $zhSlope=Query FindTools '{"query":"坡度","limit":10}'
 if(-not ($zhSlope.tools | Where-Object { $_ -match 'Slope_' })){throw 'Chinese query 坡度 failed to match Slope tool'}
 $zhBuf=Query FindTools '{"query":"缓冲区","limit":10}'
 if('Buffer_analysis' -notin $zhBuf.tools){throw 'Chinese query 缓冲区 failed to match Buffer_analysis'}
 $extInfo=Query DescribeTool '{"tool":"Slope_sa"}'
 if(-not $extInfo.extension){throw 'DescribeTool failed to report Spatial Analyst extension metadata'}
 $trace.chineseToolSearch=@{slope=$zhSlope.tools;buffer=$zhBuf.tools;extension=$extInfo.extension;licensed=$extInfo.licensed;passed=$true}
 try {Query DescribeTool '{"tool":"Select_analysis","toolbox":"C:/nonexistent/Analysis Tools.tbx"}'|Out-Null;throw 'Missing path unexpectedly accepted'} catch {if($_.Exception.ToString() -notmatch '真实工具箱目录'){throw};$trace.missingPathExplainsActualDirectory=$true}
 $trace.passed=$true
} catch {$trace.error=$_.Exception.ToString();exit 1} finally {
 if($ao){try{$ao.Shutdown()|Out-Null}catch{}}
 $trace|ConvertTo-Json -Depth 10|Set-Content -LiteralPath $Report -Encoding UTF8
}