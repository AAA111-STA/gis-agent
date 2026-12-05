function Move-InstallDirectory([string] $Source, [string] $Destination) {
    $sourcePath = [IO.Path]::GetFullPath($Source)
    $destinationPath = [IO.Path]::GetFullPath($Destination)
    $installRoot = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    foreach ($candidate in @($sourcePath, $destinationPath)) {
        if (-not $candidate.StartsWith($installRoot, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Installation move leaves its product directory: $candidate"
        }
    }
    if (Test-Path -LiteralPath $destinationPath) { throw "Destination already exists: $destinationPath" }
    try { [IO.Directory]::Move($sourcePath, $destinationPath); return }
    catch [IO.IOException] { $moveError = $_ }
    catch [UnauthorizedAccessException] { $moveError = $_ }

    # Redirected/encrypted user profiles can report a cross-volume directory move.
    # Copy the complete owned component before deleting its previous location.
    if (Get-ChildItem -LiteralPath $sourcePath -Force -Recurse -Attributes ReparsePoint | Select-Object -First 1) {
        throw $moveError
    }
    try {
        [IO.Directory]::CreateDirectory($destinationPath) | Out-Null
        foreach ($directory in [IO.Directory]::EnumerateDirectories($sourcePath, '*', [IO.SearchOption]::AllDirectories)) {
            [IO.Directory]::CreateDirectory($destinationPath + $directory.Substring($sourcePath.Length)) | Out-Null
        }
        foreach ($file in [IO.Directory]::EnumerateFiles($sourcePath, '*', [IO.SearchOption]::AllDirectories)) {
            [IO.File]::Copy($file, $destinationPath + $file.Substring($sourcePath.Length), $false)
        }
    } catch {
        if (Test-Path -LiteralPath $destinationPath) { Remove-Item -LiteralPath $destinationPath -Recurse -Force }
        throw
    }
    Remove-Item -LiteralPath $sourcePath -Recurse -Force
}
