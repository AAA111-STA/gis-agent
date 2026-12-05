[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Install', 'Uninstall')]
    [string] $Action,
    [string] $LocalAppData = [Environment]::GetFolderPath('LocalApplicationData')
)

$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetFullPath($LocalAppData)) 'GISAgent'
$marker = 'gis-agent-runtime-install.json'
$runtime = Join-Path $root 'runtime'
$node = Join-Path $root 'node'

function Assert-RegularDirectory([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected an ordinary directory: $Path"
    }
    if ($item.FullName -ne [IO.Path]::GetFullPath($Path)) {
        throw "Directory resolves outside its expected location: $Path"
    }
}

function Remove-OwnedTree([string] $Path, [string] $ExpectedParent) {
    Assert-RegularDirectory $Path
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $actualParent = (Get-Item -LiteralPath $Path -Force).Parent.FullName
    if ($actualParent -ne [IO.Path]::GetFullPath($ExpectedParent)) {
        throw "Refusing to remove a directory outside $ExpectedParent"
    }
    # PowerShell 5.1 的递归枚举/删除遇到超过 260 字符的 node_modules 路径会失败，改用扩展长度前缀。
    $prefix = '\\?\' + [IO.Path]::GetFullPath($Path)
    foreach ($item in [IO.Directory]::EnumerateFileSystemEntries($prefix, '*', [IO.SearchOption]::AllDirectories)) {
        if (([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing to remove a directory with a reparse point: $Path"
        }
    }
    [IO.Directory]::Delete($prefix, $true)
}

function Confirm-Ownership([string] $Path, [string] $Component) {
    Assert-RegularDirectory $Path
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $record = Join-Path $Path $marker
    if (-not (Test-Path -LiteralPath $record -PathType Leaf)) {
        throw "This setup does not own $Path. Move that directory before running this setup."
    }
    $identity = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
    if ($identity.product -ne 'GIS Agent' -or $identity.component -ne $Component) {
        throw "Unrecognized setup record at $record"
    }
}

function Expand-RuntimeArchive([string] $Archive, [string] $Destination) {
    # 发行包内含超过 260 字符的 node_modules 路径，PowerShell 5.1 的 ExtractToDirectory 会在此失败；
    # 用扩展长度前缀逐条解包，避免要求用户开启系统长路径开关。
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $prefix = '\\?\' + [IO.Path]::GetFullPath($Destination)
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        foreach ($entry in $zip.Entries) {
            $target = $prefix + '\' + $entry.FullName.Replace('/', '\')
            if ([string]::IsNullOrEmpty($entry.Name)) {
                [IO.Directory]::CreateDirectory($target) | Out-Null
                continue
            }
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
        }
    } finally {
        $zip.Dispose()
    }
}

function Invoke-RuntimeSetup {
    Assert-RegularDirectory $root
    if (-not (Test-Path -LiteralPath $root) -and $Action -eq 'Uninstall') {
        Write-Output 'GIS Agent runtime is already absent.'
        return
    }
    Confirm-Ownership $runtime 'runtime'
    Confirm-Ownership $node 'node'
    if ($Action -eq 'Uninstall' -and -not (Test-Path -LiteralPath $runtime) -and -not (Test-Path -LiteralPath $node)) {
        Write-Output 'GIS Agent runtime is already absent.'
        return
    }
    if ($Action -eq 'Install' -and -not [Environment]::Is64BitOperatingSystem) {
        throw 'This release requires 64-bit Windows.'
    }

    if ($Action -eq 'Install') {
        $archive = Join-Path $PSScriptRoot 'GISAgent-Runtime-win-x64.zip'
        $manifest = Join-Path $PSScriptRoot 'SHA256SUMS.txt'
        $record = @(Get-Content -LiteralPath $manifest | Where-Object {
            $_ -match '^[a-fA-F0-9]{64}  GISAgent-Runtime-win-x64\.zip$'
        })
        if ($record.Count -ne 1 -or (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $record[0].Substring(0, 64)) {
            throw 'Runtime archive checksum does not match SHA256SUMS.txt.'
        }
    }

    New-Item -Path $root -ItemType Directory -Force | Out-Null
    $transaction = Join-Path $root ('.setup-' + [Guid]::NewGuid().ToString('N'))
    $stage = Join-Path $transaction 'staged'
    $backup = Join-Path $transaction 'backup'
    $committed = $false
    $recoverable = $true
    $installed = @()
    $moved = @()
    New-Item -Path $stage, $backup -ItemType Directory -Force | Out-Null
    try {
        if ($Action -eq 'Install') {
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            Expand-RuntimeArchive $archive $stage
            foreach ($component in @('runtime', 'node')) {
                Confirm-Ownership (Join-Path $stage $component) $component
            }
            foreach ($file in @('node\node.exe', 'runtime\index.mjs', 'runtime\package-lock.json')) {
                if (-not (Test-Path -LiteralPath (Join-Path $stage $file) -PathType Leaf)) {
                    throw "Runtime archive is missing $file."
                }
            }
            $nodeVersion = & (Join-Path $stage 'node\node.exe') --version
            if ($LASTEXITCODE -ne 0 -or $nodeVersion -notmatch '^v\d+\.\d+\.\d+$') {
                throw 'Bundled Node.js failed its startup check.'
            }
        }
        foreach ($component in @('runtime', 'node')) {
            $target = Join-Path $root $component
            if (Test-Path -LiteralPath $target) {
                Move-Item -LiteralPath $target -Destination (Join-Path $backup $component)
                $moved += $component
            }
        }
        if ($Action -eq 'Install') {
            foreach ($component in @('runtime', 'node')) {
                Move-Item -LiteralPath (Join-Path $stage $component) -Destination (Join-Path $root $component)
                $installed += $component
            }
        }
        $committed = $true
    } catch {
        $recoverable = $false
        foreach ($component in $installed) {
            Move-Item -LiteralPath (Join-Path $root $component) -Destination (Join-Path $stage $component)
        }
        foreach ($component in $moved) {
            Move-Item -LiteralPath (Join-Path $backup $component) -Destination (Join-Path $root $component)
        }
        $recoverable = $true
        throw
    } finally {
        if ($committed -or $recoverable) {
            Remove-OwnedTree $transaction $root
        } else {
            Write-Warning "Recovery files are available at $transaction"
        }
    }

    if ($Action -eq 'Install') {
        Write-Output "Installed GIS Agent runtime ($nodeVersion) in $root"
    } else {
        Write-Output "Removed GIS Agent runtime from $root"
    }
}

$hasher = [Security.Cryptography.SHA256]::Create()
try {
    $key = [BitConverter]::ToString($hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($root.ToUpperInvariant())))
} finally {
    $hasher.Dispose()
}
$mutex = [Threading.Mutex]::new($false, "Local\GISAgent.RuntimeSetup.$key")
$ownsMutex = $false
try {
    try {
        $ownsMutex = $mutex.WaitOne(0)
    } catch [Threading.AbandonedMutexException] {
        $ownsMutex = $true
    }
    if (-not $ownsMutex) { throw 'GIS Agent runtime setup is already running for this directory.' }
    Invoke-RuntimeSetup
} finally {
    if ($ownsMutex) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
