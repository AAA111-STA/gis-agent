# ArcMap 版本探测与路径解析，供构建、安装、卸载和聊天链接脚本共用。
# 这里只列出实际支持的范围；本机没有安装某版本时，安装器必须拒绝把其他版本的构建装进去。

function Get-InstalledArcMapVersions {
    <#
    .SYNOPSIS
    读取注册表，返回“版本号 -> 安装目录”的映射，例如 @{ '10.8' = 'C:\Program Files (x86)\ArcGIS\Desktop10.8' }。
    .DESCRIPTION
    同时检查 32 位与 64 位注册表视图；同一个版本只保留首次解析到的目录。
    #>
    $found = @{}
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry32, [Microsoft.Win32.RegistryView]::Registry64)) {
        $machine = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
        try {
            $esri = $machine.OpenSubKey('SOFTWARE\ESRI')
            if (-not $esri) { continue }
            try {
                foreach ($name in $esri.GetSubKeyNames()) {
                    if ($name -notmatch '^Desktop(10\.[3-8])$') { continue }
                    $version = $Matches[1]
                    if ($found.ContainsKey($version)) { continue }
                    $key = $esri.OpenSubKey($name)
                    if (-not $key) { continue }
                    try { $installDir = $key.GetValue('InstallDir') }
                    finally { $key.Dispose() }
                    if ($installDir) { $found[$version] = ([string]$installDir).TrimEnd('\') }
                }
            } finally { $esri.Dispose() }
        } finally { $machine.Dispose() }
    }
    return $found
}

function Get-SortedVersions {
    <#
    .SYNOPSIS
    把版本号字符串按数值从新到旧排序。
    #>
    param([string[]]$Versions)
    return @($Versions | Sort-Object { [version]$_ } -Descending)
}

function Resolve-ArcMapVersion {
    <#
    .SYNOPSIS
    解析本次操作使用的 Desktop 版本号；未指定时选择本机已安装的最高版本。
    .PARAMETER Requested
    显式指定的版本号，例如 10.4。必须已安装，否则直接报错。
    #>
    param([string]$Requested)
    $installed = Get-InstalledArcMapVersions
    if ($Requested) {
        if (-not $installed.ContainsKey($Requested)) { throw "未检测到 ArcGIS Desktop $Requested。" }
        return $Requested
    }
    if ($installed.Count -eq 0) { throw '未检测到受支持的 ArcGIS Desktop 10.3–10.8。' }
    # 单元素结果会被函数输出展开成字符串，先强制成数组再取首位，避免把 '10.8' 取成 '1'。
    $sorted = @(Get-SortedVersions @($installed.Keys))
    return $sorted[0]
}

function Get-ArcMapInstallDir {
    <#
    .SYNOPSIS
    返回指定 Desktop 版本的安装目录；未安装时抛出异常。
    #>
    param([Parameter(Mandatory)][string]$Version)
    $installed = Get-InstalledArcMapVersions
    if (-not $installed.ContainsKey($Version)) { throw "未检测到 ArcGIS Desktop $Version。" }
    return $installed[$Version]
}

function Get-GisAgentDesktopVersion {
    <#
    .SYNOPSIS
    读取当前用户上一次安装时记录的 Desktop 版本。
    #>
    $value = [Microsoft.Win32.Registry]::GetValue('HKEY_CURRENT_USER\Software\GISAgent\ArcMap', 'DesktopVersion', $null)
    if ($value) { return [string]$value }
    return $null
}

function Get-GisAgentDesktopVersions {
    <#
    .SYNOPSIS
    扫描本机用户目录，返回仍然存在 GISAgent 安装的 Desktop 版本，按从新到旧排序。
    .DESCRIPTION
    用于卸载兜底：即使 ArcGIS 已经卸载，也要能找到并清除残留插件。
    #>
    $local = [IO.Path]::GetFullPath([Environment]::GetFolderPath('LocalApplicationData'))
    $esri = Join-Path $local 'ESRI'
    $versions = @(Get-ChildItem -LiteralPath $esri -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^Desktop(10\.[3-8])$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'GISAgent')) } |
        ForEach-Object { $_.Name.Substring('Desktop'.Length) })
    return Get-SortedVersions $versions
}

function Resolve-GisAgentDesktopVersion {
    <#
    .SYNOPSIS
    为卸载和聊天链接解析版本：显式参数 > 安装记录 > 用户目录残留 > 本机已安装的最高版本。
    #>
    param([string]$Requested)
    if ($Requested) { return $Requested }
    $registered = Get-GisAgentDesktopVersion
    if ($registered) { return $registered }
    $local = @(Get-GisAgentDesktopVersions)
    if ($local.Count -gt 0) { return $local[0] }
    return Resolve-ArcMapVersion
}
