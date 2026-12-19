<#
.SYNOPSIS
    Deploys Aegis Energy Shields to a local Barotrauma installation on Windows.

.DESCRIPTION
    Mirrors the repository mod\ folder (including prebuilt native plugin DLLs)
    into <BarotraumaDir>\LocalMods\AegisEnergyShields using robocopy /MIR, or
    creates an NTFS directory junction (-Link), or safely removes the installed
    copy/junction (-Uninstall).

    Compatible with Windows PowerShell 5.1 and PowerShell 7+. Requires no .NET
    SDK and no Administrator privileges.

.PARAMETER BarotraumaDir
    Optional path to the Barotrauma installation directory (the folder
    containing Barotrauma.exe). Overrides BARO_DIR, UserBuildData.props, and
    Steam auto-discovery.

.PARAMETER Link
    Create an NTFS directory junction instead of copying files. Useful for
    local development without Administrator privileges.

.PARAMETER Uninstall
    Safely remove <BarotraumaDir>\LocalMods\AegisEnergyShields (removes only
    the link if it is a junction/symlink, never deleting the repo mod\ folder).

.PARAMETER Force
    Bypass the running Barotrauma / DedicatedServer process check.

.EXAMPLE
    .\scripts\deploy_local.ps1

.EXAMPLE
    .\scripts\deploy_local.ps1 -BarotraumaDir "D:\SteamLibrary\steamapps\common\Barotrauma"

.EXAMPLE
    .\scripts\deploy_local.ps1 -Link

.EXAMPLE
    .\scripts\deploy_local.ps1 -Uninstall

.EXAMPLE
    .\scripts\deploy_local.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess = $true, DefaultParameterSetName = 'Copy')]
param(
    [Parameter(Position = 0)]
    [string]$BarotraumaDir,

    [Parameter(ParameterSetName = 'Link', Mandatory = $true)]
    [switch]$Link,

    [Parameter(ParameterSetName = 'Uninstall', Mandatory = $true)]
    [switch]$Uninstall,

    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ModFolderName = 'AegisEnergyShields'
$SteamAppId = '602960'
$RequiredRelativeFiles = @(
    'filelist.xml',
    'Content\PluginInfo.xml',
    'bin\Client\Windows\AegisEnergyShieldsClient.dll',
    'bin\Server\AegisEnergyShieldsServer.dll'
)

function Remove-TrailingSlash {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    $normalized = $Path.Replace('/', '\')
    $root = [System.IO.Path]::GetPathRoot($normalized)
    if (-not [string]::IsNullOrEmpty($root)) {
        if ($normalized.Length -gt $root.Length) {
            $normalized = $normalized.TrimEnd('\')
            if ($normalized.Length -lt $root.Length -or $normalized -match '^[A-Za-z]:$') {
                $normalized = $root
            }
        }
    }
    else {
        $normalized = $normalized.TrimEnd('\')
    }
    return $normalized
}

function Normalize-FullPath {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RawPath
    )

    $cleaned = $RawPath.Trim()
    $cleaned = $cleaned.Trim('"')
    if ($cleaned.Length -ge 2 -and $cleaned.StartsWith("'") -and $cleaned.EndsWith("'")) {
        $cleaned = $cleaned.Substring(1, $cleaned.Length - 2)
    }
    $cleaned = $cleaned.Trim()
    if ([string]::IsNullOrWhiteSpace($cleaned)) {
        throw 'Path cannot be empty.'
    }

    $expanded = [System.Environment]::ExpandEnvironmentVariables($cleaned)
    $expanded = $expanded.Replace('/', '\')

    if ($expanded -match '^[A-Za-z]:$') {
        $expanded = $expanded + '\'
    }

    if ($expanded -match '^[A-Za-z]:\\' -or $expanded -match '^\\\\' -or $expanded -match '^[A-Za-z]:') {
        $full = [System.IO.Path]::GetFullPath($expanded)
    }
    elseif ($expanded -match '^\\') {
        $baseDir = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
        $baseRoot = [System.IO.Path]::GetPathRoot($baseDir)
        $full = [System.IO.Path]::GetFullPath((Join-Path -Path $baseRoot -ChildPath $expanded.TrimStart('\')))
    }
    else {
        $baseDir = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
        $full = [System.IO.Path]::GetFullPath((Join-Path -Path $baseDir -ChildPath $expanded))
    }

    return (Remove-TrailingSlash -Path $full)
}

function Test-BarotraumaExecutable {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Dir
    )

    $clientExe = Join-Path -Path $Dir -ChildPath 'Barotrauma.exe'
    $serverExe = Join-Path -Path $Dir -ChildPath 'DedicatedServer.exe'
    return (Test-Path -LiteralPath $clientExe -PathType Leaf) -or (Test-Path -LiteralPath $serverExe -PathType Leaf)
}

function Test-PathsOverlap {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PathA,

        [Parameter(Mandatory = $true)]
        [string]$PathB
    )

    $a = Remove-TrailingSlash -Path $PathA
    $b = Remove-TrailingSlash -Path $PathB

    if ([string]::Equals($a, $b, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }

    $aPrefix = if ($a.EndsWith('\')) { $a } else { $a + '\' }
    $bPrefix = if ($b.EndsWith('\')) { $b } else { $b + '\' }

    if ($a.StartsWith($bPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }
    if ($b.StartsWith($aPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $true
    }

    return $false
}

function Get-PathAttributesOrNull {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    try {
        return [System.IO.File]::GetAttributes($Path)
    }
    catch [System.IO.FileNotFoundException] {
        return $null
    }
    catch [System.IO.DirectoryNotFoundException] {
        return $null
    }
}

function Test-IsReparsePoint {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    $attrs = Get-PathAttributesOrNull -Path $Path
    if ($null -eq $attrs) {
        return $false
    }
    return (($attrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Get-ReparsePointTarget {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    try {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    }
    catch {
        return $null
    }
    $rawTarget = $null

    $targetProp = $item.PSObject.Properties['Target']
    if ($null -ne $targetProp -and $null -ne $targetProp.Value) {
        if ($targetProp.Value -is [string]) {
            if (-not [string]::IsNullOrWhiteSpace($targetProp.Value)) {
                $rawTarget = $targetProp.Value
            }
        }
        elseif ($targetProp.Value -is [System.Collections.IEnumerable]) {
            foreach ($entry in $targetProp.Value) {
                $candidate = [string]$entry
                if (-not [string]::IsNullOrWhiteSpace($candidate)) {
                    $rawTarget = $candidate
                    break
                }
            }
        }
        else {
            $candidate = [string]$targetProp.Value
            if (-not [string]::IsNullOrWhiteSpace($candidate)) {
                $rawTarget = $candidate
            }
        }
    }

    if ([string]::IsNullOrWhiteSpace($rawTarget)) {
        $linkProp = $item.PSObject.Properties['LinkTarget']
        if ($null -ne $linkProp -and $null -ne $linkProp.Value) {
            $candidate = [string]$linkProp.Value
            if (-not [string]::IsNullOrWhiteSpace($candidate)) {
                $rawTarget = $candidate
            }
        }
    }

    if ([string]::IsNullOrWhiteSpace($rawTarget)) {
        return $null
    }

    $cleaned = $rawTarget.Trim()
    if ($cleaned.StartsWith('\??\UNC\', [System.StringComparison]::OrdinalIgnoreCase)) {
        $cleaned = '\\' + $cleaned.Substring(8)
    }
    elseif ($cleaned.StartsWith('\\?\UNC\', [System.StringComparison]::OrdinalIgnoreCase)) {
        $cleaned = '\\' + $cleaned.Substring(8)
    }
    elseif ($cleaned.StartsWith('\??\', [System.StringComparison]::OrdinalIgnoreCase)) {
        $cleaned = $cleaned.Substring(4)
    }
    elseif ($cleaned.StartsWith('\\?\', [System.StringComparison]::OrdinalIgnoreCase)) {
        $cleaned = $cleaned.Substring(4)
    }

    $cleaned = $cleaned.Replace('/', '\')
    if (-not ($cleaned -match '^[A-Za-z]:\\' -or $cleaned -match '^\\\\')) {
        $parentDir = Split-Path -Parent $Path
        $cleaned = Join-Path -Path $parentDir -ChildPath $cleaned
    }

    try {
        return (Normalize-FullPath -RawPath $cleaned)
    }
    catch {
        return (Remove-TrailingSlash -Path $cleaned)
    }
}

function Remove-ModDestination {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    $attrs = Get-PathAttributesOrNull -Path $Path
    if ($null -eq $attrs) {
        return
    }

    $isReparse = (($attrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
    $isDirectory = (($attrs -band [System.IO.FileAttributes]::Directory) -ne 0)

    if ($isReparse) {
        if ($isDirectory) {
            if ($PSCmdlet.ShouldProcess($Path, 'Remove directory junction/symlink (link only)')) {
                [System.IO.Directory]::Delete($Path, $false)
            }
        }
        else {
            if ($PSCmdlet.ShouldProcess($Path, 'Remove file symlink/reparse point (link only)')) {
                [System.IO.File]::Delete($Path)
            }
        }
    }
    elseif ($isDirectory) {
        if ($PSCmdlet.ShouldProcess($Path, 'Remove directory recursively')) {
            Remove-Item -LiteralPath $Path -Recurse -Force
        }
    }
    else {
        if ($PSCmdlet.ShouldProcess($Path, 'Remove file')) {
            Remove-Item -LiteralPath $Path -Force
        }
    }
}

function Get-RegistryStringValue {
    param(
        [Parameter(Mandatory = $true)]
        [string]$RegistryPath,

        [Parameter(Mandatory = $true)]
        [string]$ValueName
    )

    try {
        if (-not (Test-Path -LiteralPath $RegistryPath)) {
            return $null
        }
        $props = Get-ItemProperty -LiteralPath $RegistryPath -ErrorAction SilentlyContinue
        if ($null -eq $props) {
            return $null
        }
        $prop = $props.PSObject.Properties[$ValueName]
        if ($null -eq $prop -or $null -eq $prop.Value) {
            return $null
        }
        $val = [string]$prop.Value
        if ([string]::IsNullOrWhiteSpace($val)) {
            return $null
        }
        return $val
    }
    catch {
        return $null
    }
}

function Unescape-VdfString {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Value
    )

    return $Value.Replace('\\', '\').Replace('/', '\')
}

function Get-SteamLibraryRoots {
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $libraries = New-Object 'System.Collections.Generic.List[string]'

    $registryChecks = @(
        [PSCustomObject]@{ Path = 'HKCU:\Software\Valve\Steam'; Name = 'SteamPath' },
        [PSCustomObject]@{ Path = 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam'; Name = 'InstallPath' },
        [PSCustomObject]@{ Path = 'HKLM:\SOFTWARE\Valve\Steam'; Name = 'InstallPath' }
    )

    $steamRoots = New-Object 'System.Collections.Generic.List[string]'
    $seenRoots = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

    foreach ($check in $registryChecks) {
        $rawRoot = Get-RegistryStringValue -RegistryPath $check.Path -ValueName $check.Name
        if ([string]::IsNullOrWhiteSpace($rawRoot)) {
            continue
        }
        try {
            $normRoot = Normalize-FullPath -RawPath $rawRoot
            if ($seenRoots.Add($normRoot)) {
                $steamRoots.Add($normRoot)
            }
        }
        catch {
            continue
        }
    }

    foreach ($steamRoot in $steamRoots) {
        if ($seen.Add($steamRoot)) {
            $libraries.Add($steamRoot)
        }

        $vdfCandidates = @(
            (Join-Path -Path (Join-Path -Path $steamRoot -ChildPath 'steamapps') -ChildPath 'libraryfolders.vdf'),
            (Join-Path -Path (Join-Path -Path $steamRoot -ChildPath 'config') -ChildPath 'libraryfolders.vdf')
        )

        foreach ($vdfPath in $vdfCandidates) {
            if (-not (Test-Path -LiteralPath $vdfPath -PathType Leaf)) {
                continue
            }

            $lines = $null
            try {
                $lines = [System.IO.File]::ReadAllLines($vdfPath)
            }
            catch {
                continue
            }

            $depth = 0
            $inApps = $false
            $appsDepth = -1
            $pendingKey = $null

            foreach ($line in $lines) {
                if ([string]::IsNullOrWhiteSpace($line)) {
                    continue
                }

                $mKeyBrace = [regex]::Match($line, '^\s*"([^"]+)"\s*\{\s*$')
                if ($mKeyBrace.Success) {
                    $depth++
                    if ([string]::Equals($mKeyBrace.Groups[1].Value, 'apps', [System.StringComparison]::OrdinalIgnoreCase)) {
                        $inApps = $true
                        $appsDepth = $depth
                    }
                    $pendingKey = $null
                    continue
                }

                if ($line -match '^\s*\{\s*$') {
                    $depth++
                    if ($null -ne $pendingKey -and [string]::Equals($pendingKey, 'apps', [System.StringComparison]::OrdinalIgnoreCase)) {
                        $inApps = $true
                        $appsDepth = $depth
                    }
                    $pendingKey = $null
                    continue
                }

                if ($line -match '^\s*\}\s*$') {
                    if ($inApps -and $depth -eq $appsDepth) {
                        $inApps = $false
                        $appsDepth = -1
                    }
                    if ($depth -gt 0) {
                        $depth--
                    }
                    $pendingKey = $null
                    continue
                }

                $mKeyOnly = [regex]::Match($line, '^\s*"([^"]+)"\s*$')
                if ($mKeyOnly.Success) {
                    $pendingKey = $mKeyOnly.Groups[1].Value
                    continue
                }

                if ($inApps) {
                    continue
                }

                $rawLibPath = $null
                $mModern = [regex]::Match($line, '^\s*"path"\s+"([^"]+)"\s*$', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
                if ($mModern.Success) {
                    $rawLibPath = Unescape-VdfString -Value $mModern.Groups[1].Value
                }
                elseif ($depth -le 1) {
                    $mLegacy = [regex]::Match($line, '^\s*"\d+"\s+"([^"]+)"\s*$')
                    if ($mLegacy.Success) {
                        $candidateLib = Unescape-VdfString -Value $mLegacy.Groups[1].Value
                        if ($candidateLib -match '^[A-Za-z]:[\\/]' -or $candidateLib -match '^\\\\') {
                            $rawLibPath = $candidateLib
                        }
                    }
                }

                if (-not [string]::IsNullOrWhiteSpace($rawLibPath)) {
                    try {
                        $normLib = Normalize-FullPath -RawPath $rawLibPath
                        if ($seen.Add($normLib)) {
                            $libraries.Add($normLib)
                        }
                    }
                    catch {
                        continue
                    }
                }
            }
        }
    }

    foreach ($lib in $libraries) {
        Write-Output $lib
    }
}

function Get-AppManifestInstallDir {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ManifestPath
    )

    try {
        $lines = [System.IO.File]::ReadAllLines($ManifestPath)
    }
    catch {
        return $null
    }

    foreach ($line in $lines) {
        $m = [regex]::Match($line, '^\s*"installdir"\s+"([^"]+)"\s*$', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
        if ($m.Success) {
            $dirName = (Unescape-VdfString -Value $m.Groups[1].Value).Trim().Trim('\')
            if (-not [string]::IsNullOrWhiteSpace($dirName)) {
                return $dirName
            }
        }
    }

    return $null
}

function Get-UserBuildDataBarotraumaDir {
    param(
        [Parameter(Mandatory = $true)]
        [string]$PropsFilePath
    )

    if (-not (Test-Path -LiteralPath $PropsFilePath -PathType Leaf)) {
        return $null
    }

    $stream = $null
    $reader = $null
    try {
        $settings = New-Object System.Xml.XmlReaderSettings
        $settings.IgnoreComments = $true
        $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit

        $stream = [System.IO.File]::OpenRead($PropsFilePath)
        $reader = [System.Xml.XmlReader]::Create($stream, $settings)
        $xmlDoc = New-Object System.Xml.XmlDocument
        $xmlDoc.Load($reader)

        $nodes = $xmlDoc.SelectNodes('//*[local-name()="BarotraumaDir"]')
        if ($null -eq $nodes) {
            return $null
        }

        foreach ($node in $nodes) {
            if ($null -eq $node) {
                continue
            }
            $text = [string]$node.InnerText
            if (-not [string]::IsNullOrWhiteSpace($text)) {
                return $text.Trim()
            }
        }

        return $null
    }
    catch {
        Write-Warning ("Could not parse '{0}': {1}" -f $PropsFilePath, $_.Exception.Message)
        return $null
    }
    finally {
        if ($null -ne $reader) {
            $reader.Close()
        }
        if ($null -ne $stream) {
            $stream.Dispose()
        }
    }
}

function Resolve-BarotraumaDir {
    param(
        [string]$ExplicitDir,

        [Parameter(Mandatory = $true)]
        [string]$RepoRoot
    )

    $searched = New-Object 'System.Collections.Generic.List[string]'
    $searchedSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

    # 1. Explicit -BarotraumaDir parameter
    if (-not [string]::IsNullOrWhiteSpace($ExplicitDir)) {
        $candidate = Normalize-FullPath -RawPath $ExplicitDir
        if (-not (Test-Path -LiteralPath $candidate -PathType Container)) {
            throw ("Specified -BarotraumaDir directory does not exist: {0}" -f $candidate)
        }
        if (-not (Test-BarotraumaExecutable -Dir $candidate)) {
            Write-Warning ("Neither Barotrauma.exe nor DedicatedServer.exe was found in '{0}'. Proceeding anyway." -f $candidate)
        }
        return [PSCustomObject]@{
            Path   = $candidate
            Source = '-BarotraumaDir'
        }
    }

    # 2. BARO_DIR environment variable
    $envBaroDir = [System.Environment]::GetEnvironmentVariable('BARO_DIR')
    if (-not [string]::IsNullOrWhiteSpace($envBaroDir)) {
        $candidate = Normalize-FullPath -RawPath $envBaroDir
        if (-not (Test-Path -LiteralPath $candidate -PathType Container)) {
            throw ("BARO_DIR environment variable points to a directory that does not exist: {0}" -f $candidate)
        }
        if (-not (Test-BarotraumaExecutable -Dir $candidate)) {
            Write-Warning ("Neither Barotrauma.exe nor DedicatedServer.exe was found in BARO_DIR '{0}'. Proceeding anyway." -f $candidate)
        }
        return [PSCustomObject]@{
            Path   = $candidate
            Source = 'BARO_DIR'
        }
    }

    # 3. <RepoRoot>\UserBuildData.props
    $propsPath = Join-Path -Path $RepoRoot -ChildPath 'UserBuildData.props'
    $rawPropsDir = Get-UserBuildDataBarotraumaDir -PropsFilePath $propsPath
    if (-not [string]::IsNullOrWhiteSpace($rawPropsDir)) {
        if ($rawPropsDir -match '\$\([^)]+\)') {
            Write-Warning ("UserBuildData.props contains an unexpanded MSBuild property in <BarotraumaDir> ('{0}'); continuing discovery." -f $rawPropsDir)
        }
        else {
            try {
                $candidate = Normalize-FullPath -RawPath $rawPropsDir
                if ($searchedSet.Add($candidate)) {
                    $searched.Add($candidate)
                }
                if (Test-Path -LiteralPath $candidate -PathType Container) {
                    if (-not (Test-BarotraumaExecutable -Dir $candidate)) {
                        Write-Warning ("Neither Barotrauma.exe nor DedicatedServer.exe was found in UserBuildData.props BarotraumaDir '{0}'. Proceeding anyway." -f $candidate)
                    }
                    return [PSCustomObject]@{
                        Path   = $candidate
                        Source = 'UserBuildData.props'
                    }
                }
                else {
                    Write-Warning ("UserBuildData.props BarotraumaDir does not exist: '{0}'; continuing discovery." -f $candidate)
                }
            }
            catch {
                Write-Warning ("Ignoring invalid UserBuildData.props BarotraumaDir '{0}': {1}" -f $rawPropsDir, $_.Exception.Message)
            }
        }
    }

    # 4. Steam auto-discovery (AppID 602960)
    $steamLibraries = @(Get-SteamLibraryRoots)
    foreach ($libRoot in $steamLibraries) {
        $steamAppsDir = Join-Path -Path $libRoot -ChildPath 'steamapps'
        $commonDir = Join-Path -Path $steamAppsDir -ChildPath 'common'
        $manifestPath = Join-Path -Path $steamAppsDir -ChildPath ("appmanifest_{0}.acf" -f $SteamAppId)

        $libCandidates = New-Object 'System.Collections.Generic.List[string]'
        $libCandidateSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

        if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
            $installDirName = Get-AppManifestInstallDir -ManifestPath $manifestPath
            if (-not [string]::IsNullOrWhiteSpace($installDirName)) {
                try {
                    $manifestCandidate = Normalize-FullPath -RawPath (Join-Path -Path $commonDir -ChildPath $installDirName)
                    if ($libCandidateSet.Add($manifestCandidate)) {
                        $libCandidates.Add($manifestCandidate)
                    }
                }
                catch {
                    # Ignore malformed installdir
                }
            }
        }

        try {
            $defaultLibCandidate = Normalize-FullPath -RawPath (Join-Path -Path $commonDir -ChildPath 'Barotrauma')
            if ($libCandidateSet.Add($defaultLibCandidate)) {
                $libCandidates.Add($defaultLibCandidate)
            }
        }
        catch {
            # Ignore malformed path
        }

        foreach ($cand in $libCandidates) {
            if ($searchedSet.Add($cand)) {
                $searched.Add($cand)
            }
            if ((Test-Path -LiteralPath $cand -PathType Container) -and (Test-BarotraumaExecutable -Dir $cand)) {
                return [PSCustomObject]@{
                    Path   = $cand
                    Source = 'Steam auto-discovery'
                }
            }
        }
    }

    # 5. Fallback defaults (prefer one with exe, accept existing)
    $fallbackBases = @(
        [System.Environment]::GetEnvironmentVariable('ProgramFiles(x86)'),
        [System.Environment]::GetEnvironmentVariable('ProgramFiles')
    )
    $fallbackCandidates = New-Object 'System.Collections.Generic.List[string]'
    $fallbackSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

    foreach ($base in $fallbackBases) {
        if ([string]::IsNullOrWhiteSpace($base)) {
            continue
        }
        try {
            $cand = Normalize-FullPath -RawPath (Join-Path -Path $base -ChildPath 'Steam\steamapps\common\Barotrauma')
            if ($fallbackSet.Add($cand)) {
                $fallbackCandidates.Add($cand)
            }
            if ($searchedSet.Add($cand)) {
                $searched.Add($cand)
            }
        }
        catch {
            continue
        }
    }

    foreach ($cand in $fallbackCandidates) {
        if ((Test-Path -LiteralPath $cand -PathType Container) -and (Test-BarotraumaExecutable -Dir $cand)) {
            return [PSCustomObject]@{
                Path   = $cand
                Source = 'Default Steam path'
            }
        }
    }

    foreach ($cand in $fallbackCandidates) {
        if (Test-Path -LiteralPath $cand -PathType Container) {
            Write-Warning ("Neither Barotrauma.exe nor DedicatedServer.exe was found in '{0}'. Proceeding anyway." -f $cand)
            return [PSCustomObject]@{
                Path   = $cand
                Source = 'Default Steam path'
            }
        }
    }

    # 6. Fail cleanly with actionable instructions
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('Could not locate your Barotrauma installation directory.')
    if ($searched.Count -gt 0) {
        [void]$sb.AppendLine('Searched paths:')
        foreach ($p in $searched) {
            [void]$sb.AppendLine(('  - {0}' -f $p))
        }
    }
    else {
        [void]$sb.AppendLine('No Steam library paths or default install directories were found.')
    }
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('Specify your Barotrauma directory using one of these methods:')
    [void]$sb.AppendLine('  1. CLI argument:')
    [void]$sb.AppendLine('       .\scripts\deploy_local.ps1 -BarotraumaDir "D:\SteamLibrary\steamapps\common\Barotrauma"')
    [void]$sb.AppendLine('       scripts\deploy_local.cmd "D:\SteamLibrary\steamapps\common\Barotrauma"')
    [void]$sb.AppendLine('  2. Environment variable (BARO_DIR):')
    [void]$sb.AppendLine('       $env:BARO_DIR = "D:\SteamLibrary\steamapps\common\Barotrauma"')
    [void]$sb.AppendLine('       .\scripts\deploy_local.ps1')
    [void]$sb.AppendLine('  3. Local UserBuildData.props (copy UserBuildData.props.example):')
    [void]$sb.AppendLine('       <BarotraumaDir>D:\SteamLibrary\steamapps\common\Barotrauma</BarotraumaDir>')

    throw $sb.ToString().TrimEnd()
}

function Assert-RequiredModFiles {
    param(
        [Parameter(Mandatory = $true)]
        [string]$BaseDir,

        [Parameter(Mandatory = $true)]
        [string]$Label
    )

    if (-not (Test-Path -LiteralPath $BaseDir -PathType Container)) {
        throw ("{0} directory does not exist: {1}" -f $Label, $BaseDir)
    }

    $missing = New-Object 'System.Collections.Generic.List[string]'
    foreach ($relPath in $RequiredRelativeFiles) {
        $fullFile = Join-Path -Path $BaseDir -ChildPath $relPath
        if (-not (Test-Path -LiteralPath $fullFile -PathType Leaf)) {
            $missing.Add($fullFile)
        }
    }

    if ($missing.Count -gt 0) {
        $sb = New-Object System.Text.StringBuilder
        [void]$sb.AppendLine(("{0} is missing required Aegis Energy Shields file(s):" -f $Label))
        foreach ($m in $missing) {
            [void]$sb.AppendLine(('  - {0}' -f $m))
        }
        throw $sb.ToString().TrimEnd()
    }
}

function Assert-GameNotRunning {
    param(
        [switch]$ForceOverride,
        [bool]$IsWhatIf
    )

    $procs = @(Get-Process -Name 'Barotrauma', 'DedicatedServer' -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        return
    }

    $procList = New-Object 'System.Collections.Generic.List[string]'
    foreach ($p in $procs) {
        $procList.Add(('{0} (PID {1})' -f $p.ProcessName, $p.Id))
    }
    $summary = [string]::Join(', ', $procList.ToArray())

    if ($ForceOverride) {
        Write-Warning ("Detected running process(es): {0}. Continuing because -Force was specified (locked DLLs may still fail)." -f $summary)
        return
    }

    if ($IsWhatIf) {
        Write-Warning ("Detected running process(es): {0}. Windows locks loaded plugin DLLs while Barotrauma is running; close Barotrauma before running without -WhatIf (or pass -Force)." -f $summary)
        return
    }

    throw ("Detected running process(es): {0}. Windows locks loaded native plugin DLLs while Barotrauma is running. Close Barotrauma / DedicatedServer and retry, or pass -Force to override." -f $summary)
}

function Ensure-LocalModsDir {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [Parameter(Mandatory = $true)]
        [string]$LocalModsPath
    )

    $attrs = Get-PathAttributesOrNull -Path $LocalModsPath
    if ($null -ne $attrs) {
        $isDir = (($attrs -band [System.IO.FileAttributes]::Directory) -ne 0)
        if (-not $isDir) {
            throw ("LocalMods path exists but is not a directory: {0}" -f $LocalModsPath)
        }
        return
    }

    if ($PSCmdlet.ShouldProcess($LocalModsPath, 'Create LocalMods directory')) {
        [System.IO.Directory]::CreateDirectory($LocalModsPath) | Out-Null
    }
}

function Invoke-RobocopyMirror {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [Parameter(Mandatory = $true)]
        [string]$SourcePath,

        [Parameter(Mandatory = $true)]
        [string]$DestinationPath
    )

    $srcClean = Remove-TrailingSlash -Path $SourcePath
    $dstClean = Remove-TrailingSlash -Path $DestinationPath

    if (-not $PSCmdlet.ShouldProcess($dstClean, ("Mirror '{0}' via robocopy /MIR" -f $srcClean))) {
        return
    }

    $robocopyExe = 'robocopy.exe'
    $sysDir = [System.Environment]::SystemDirectory
    if (-not [string]::IsNullOrWhiteSpace($sysDir)) {
        $sysRobocopy = Join-Path -Path $sysDir -ChildPath 'robocopy.exe'
        if (Test-Path -LiteralPath $sysRobocopy -PathType Leaf) {
            $robocopyExe = $sysRobocopy
        }
    }

    $roboArgs = @(
        $srcClean,
        $dstClean,
        '/MIR',
        '/FFT',
        '/R:2',
        '/W:1',
        '/NP',
        '/NFL',
        '/NDL',
        '/NJH',
        '/NJS',
        '/XF', '.DS_Store', 'Thumbs.db', 'desktop.ini',
        '/XD', '.git', '__pycache__'
    )

    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $roboOutput = @()
    $roboExitCode = 16
    try {
        $roboOutput = @(& $robocopyExe @roboArgs 2>&1)
        $roboExitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $prevEap
    }

    if ($null -eq $roboExitCode -or $roboExitCode -lt 0 -or $roboExitCode -ge 8) {
        $exitCodeText = if ($null -eq $roboExitCode) { '<null>' } else { [string]$roboExitCode }
        $sb = New-Object System.Text.StringBuilder
        [void]$sb.AppendLine(("robocopy failed with exit code {0}." -f $exitCodeText))
        foreach ($line in $roboOutput) {
            if ($null -ne $line) {
                $text = $line.ToString().TrimEnd()
                if (-not [string]::IsNullOrWhiteSpace($text)) {
                    [void]$sb.AppendLine(('  {0}' -f $text))
                }
            }
        }
        throw $sb.ToString().TrimEnd()
    }
}

function Unblock-DeployedDlls {
    param(
        [Parameter(Mandatory = $true)]
        [string]$BinDir,

        [switch]$OnlyIfZoneIdentifier
    )

    if (-not (Test-Path -LiteralPath $BinDir -PathType Container)) {
        return
    }

    $dlls = @(Get-ChildItem -LiteralPath $BinDir -Filter '*.dll' -Recurse -File -ErrorAction SilentlyContinue)
    foreach ($dll in $dlls) {
        if ($OnlyIfZoneIdentifier) {
            $zoneStream = @(Get-Item -LiteralPath $dll.FullName -Stream 'Zone.Identifier' -ErrorAction SilentlyContinue)
            if ($zoneStream.Count -eq 0) {
                continue
            }
        }
        Unblock-File -LiteralPath $dll.FullName -ErrorAction SilentlyContinue
    }
}

try {
    $isWhatIf = [bool]$WhatIfPreference
    $mode = $PSCmdlet.ParameterSetName

    $scriptDir = Normalize-FullPath -RawPath $PSScriptRoot
    $repoRoot = Normalize-FullPath -RawPath (Split-Path -Parent $scriptDir)
    $sourceDir = Normalize-FullPath -RawPath (Join-Path -Path $repoRoot -ChildPath 'mod')

    $resolved = Resolve-BarotraumaDir -ExplicitDir $BarotraumaDir -RepoRoot $repoRoot
    $baroRoot = $resolved.Path
    $localModsDir = Normalize-FullPath -RawPath (Join-Path -Path $baroRoot -ChildPath 'LocalMods')
    $destDir = Normalize-FullPath -RawPath (Join-Path -Path $localModsDir -ChildPath $ModFolderName)

    if (Test-PathsOverlap -PathA $sourceDir -PathB $destDir) {
        throw ("Refusing to proceed because destination '{0}' overlaps repository source '{1}'." -f $destDir, $sourceDir)
    }

    if ($mode -ne 'Uninstall') {
        Assert-RequiredModFiles -BaseDir $sourceDir -Label 'Repository mod source'
    }

    Assert-GameNotRunning -ForceOverride:$Force -IsWhatIf:$isWhatIf

    if ($mode -eq 'Uninstall') {
        $existingAttrs = Get-PathAttributesOrNull -Path $destDir
        if ($null -eq $existingAttrs) {
            Write-Host ("Aegis Energy Shields is not installed at '{0}'. Nothing to remove." -f $destDir)
            exit 0
        }

        $wasReparse = (($existingAttrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
        Remove-ModDestination -Path $destDir

        if ($isWhatIf) {
            Write-Host ''
            Write-Host 'Dry run (-WhatIf) complete. No files were modified.'
            Write-Host ("  Mode          : Uninstall")
            Write-Host ("  BarotraumaDir : {0} ({1})" -f $baroRoot, $resolved.Source)
            Write-Host ("  Target        : {0}" -f $destDir)
            exit 0
        }

        if ($null -ne (Get-PathAttributesOrNull -Path $destDir)) {
            throw ("Failed to remove '{0}'." -f $destDir)
        }

        Write-Host ''
        Write-Host 'Aegis Energy Shields uninstalled.'
        Write-Host ("  BarotraumaDir : {0} ({1})" -f $baroRoot, $resolved.Source)
        Write-Host ("  Removed       : {0}" -f $destDir)
        if ($wasReparse) {
            Write-Host ("  Note          : Removed junction/symlink only; repository '{0}' was untouched." -f $sourceDir)
        }
        exit 0
    }

    Ensure-LocalModsDir -LocalModsPath $localModsDir

    $modeLabel = 'Copy (robocopy /MIR)'
    if ($mode -eq 'Copy') {
        $destAttrs = Get-PathAttributesOrNull -Path $destDir
        if ($null -ne $destAttrs) {
            $isReparse = (($destAttrs -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
            $isDir = (($destAttrs -band [System.IO.FileAttributes]::Directory) -ne 0)
            if ($isReparse -or (-not $isDir)) {
                Remove-ModDestination -Path $destDir
            }
        }

        Invoke-RobocopyMirror -SourcePath $sourceDir -DestinationPath $destDir

        if (-not $isWhatIf) {
            Unblock-DeployedDlls -BinDir (Join-Path -Path $destDir -ChildPath 'bin')
        }
    }
    elseif ($mode -eq 'Link') {
        $modeLabel = 'Link (NTFS Junction)'
        $alreadyLinked = $false

        $destAttrs = Get-PathAttributesOrNull -Path $destDir
        if ($null -ne $destAttrs) {
            $isDestDir = (($destAttrs -band [System.IO.FileAttributes]::Directory) -ne 0)
            if ($isDestDir -and (Test-IsReparsePoint -Path $destDir)) {
                $existingTarget = Get-ReparsePointTarget -Path $destDir
                if (-not [string]::IsNullOrWhiteSpace($existingTarget) -and [string]::Equals($existingTarget, $sourceDir, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $alreadyLinked = $true
                    $modeLabel = 'Link (NTFS Junction, already linked)'
                }
            }

            if (-not $alreadyLinked) {
                Remove-ModDestination -Path $destDir
            }
        }

        if (-not $alreadyLinked) {
            if ($PSCmdlet.ShouldProcess($destDir, ("Create directory junction -> '{0}'" -f $sourceDir))) {
                New-Item -ItemType Junction -Path $destDir -Target $sourceDir | Out-Null
            }
        }

        if (-not $isWhatIf) {
            Unblock-DeployedDlls -BinDir (Join-Path -Path $sourceDir -ChildPath 'bin') -OnlyIfZoneIdentifier
        }
    }

    if ($isWhatIf) {
        Write-Host ''
        Write-Host 'Dry run (-WhatIf) complete. No files were modified.'
        Write-Host ("  Mode          : {0}" -f $modeLabel)
        Write-Host ("  BarotraumaDir : {0} ({1})" -f $baroRoot, $resolved.Source)
        Write-Host ("  Source        : {0}" -f $sourceDir)
        Write-Host ("  Destination   : {0}" -f $destDir)
        exit 0
    }

    Assert-RequiredModFiles -BaseDir $destDir -Label 'Deployed destination'

    Write-Host ''
    Write-Host 'Aegis Energy Shields deployed successfully.'
    Write-Host ("  Mode          : {0}" -f $modeLabel)
    Write-Host ("  BarotraumaDir : {0} ({1})" -f $baroRoot, $resolved.Source)
    Write-Host ("  Source        : {0}" -f $sourceDir)
    Write-Host ("  Destination   : {0}" -f $destDir)
    Write-Host ("  Verified      : {0}/{0} required files present" -f $RequiredRelativeFiles.Count)
    Write-Host ''
    Write-Host 'Next steps:'
    Write-Host '  1. Restart Barotrauma (fully quit and relaunch so LocalMods and plugin DLLs are discovered).'
    Write-Host '  2. Disable any Steam Workshop copy of Aegis Energy Shields first to avoid duplicate package conflicts.'
    Write-Host '  3. Open Mods and enable Aegis Energy Shields (place it above Home & Harbor Expansion if owned).'
    Write-Host '  4. Accept the one-time security prompt for unsigned community native plugins, then restart Barotrauma.'
    Write-Host '  5. Verify in-game by pressing F3 and running: aegis_selftest'

    exit 0
}
catch {
    [Console]::Error.WriteLine(('ERROR: {0}' -f $_.Exception.Message))
    exit 1
}
