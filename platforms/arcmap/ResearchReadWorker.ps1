param([Parameter(Mandatory=$true)][string]$AssemblyPath,[Parameter(Mandatory=$true)][string]$Request,[Parameter(Mandatory=$true)][string]$Result)
$ErrorActionPreference='Stop'
$folder=[IO.Path]::GetDirectoryName($AssemblyPath)
[void][Reflection.Assembly]::LoadFrom((Join-Path $folder 'Newtonsoft.Json.dll'))
$assembly=[Reflection.Assembly]::LoadFrom($AssemblyPath)
try {
    $inputObject=[Newtonsoft.Json.Linq.JObject]::Parse([IO.File]::ReadAllText($Request))
    $method=$assembly.GetType('GisAgent.ArcMap.ResearchFiles',$true).GetMethod('Read',[Reflection.BindingFlags]'Static,NonPublic')
    $parameters=[object[]]::new(1);$parameters[0]=$inputObject
    $outputObject=$method.Invoke($null,$parameters)
    [IO.File]::WriteAllText($Result,$outputObject.ToString(),[Text.UTF8Encoding]::new($false))
} catch {
    $errorObject=[Newtonsoft.Json.Linq.JObject]::new();$failure=$_.Exception
    while($failure.InnerException){$failure=$failure.InnerException}
    $errorObject['error']=[Newtonsoft.Json.Linq.JValue]::new($failure.Message)
    [IO.File]::WriteAllText($Result,$errorObject.ToString(),[Text.UTF8Encoding]::new($false));exit 1
}
