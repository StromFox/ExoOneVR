[CmdletBinding()]
param(
    [string]$GamePath = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 773370' -ErrorAction SilentlyContinue).InstallLocation,
    [string]$Destination = (Join-Path $PSScriptRoot '.work\Exo One VR Test'),
    [string]$DependencyCache = (Join-Path $PSScriptRoot '.work'),
    [string]$Plugin = (Join-Path $PSScriptRoot 'dist\ExoOneVR.dll'),
    [switch]$ReportProgress
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'launcher\VrPayload.ps1')
$DependencyCache = [IO.Path]::GetFullPath($DependencyCache).TrimEnd('\')

Write-InstallProgress 5 'Verifying the Steam game build'
if (!$GamePath) { throw 'Pass -GamePath pointing to the installed Steam copy of Exo One.' }
$source = (Get-Item -LiteralPath $GamePath).FullName.TrimEnd('\')
$target = [IO.Path]::GetFullPath($Destination).TrimEnd('\')
$marker = Join-Path $target 'exo-one-vr-copy.json'
$samePath = [StringComparison]::OrdinalIgnoreCase

if ($target.Equals($source, $samePath) -or $target.StartsWith("$source\", $samePath) -or $source.StartsWith("$target\", $samePath)) {
    throw 'The original game and the test copy must be in separate directory trees.'
}
if (!(Test-Path -LiteralPath $Plugin -PathType Leaf)) { throw "Build the plugin first or pass -Plugin. Missing $Plugin" }

Assert-GameBuild $source

for ($directory = [IO.DirectoryInfo]::new($target); $directory; $directory = $directory.Parent) {
    if ($directory.Exists -and ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "The test copy path traverses a junction or symbolic link: $directory"
    }
}

function Enable-UnityLog($copyPath) {
    $doorstop = Join-Path $copyPath 'doorstop_config.ini'
    $item = Get-Item -LiteralPath $doorstop
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The staged Doorstop config is a symbolic link.' }
    $config = [IO.File]::ReadAllText($doorstop)
    $updated = $config -replace '(?m)^redirect_output_log\s*=\s*(?:true|false)[ \t]*', 'redirect_output_log = true'
    if ($updated -cne $config) { [IO.File]::WriteAllText($doorstop, $updated) }
}

if (Test-Path -LiteralPath $marker -PathType Leaf) {
    $state = Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json
    if ($state.AppId -ne 773370 -or $state.SteamBuild -ne '16676923' -or !$source.Equals($state.Source, $samePath)) {
        throw 'Choose an empty destination for this source installation.'
    }
    $pluginDirectory = Join-Path $target 'BepInEx\plugins\ExoOneVR'
    if (!(Test-Path -LiteralPath $pluginDirectory -PathType Container)) {
        throw 'The staged plugin directory is missing. Choose a fresh destination.'
    }
    for ($directory = Get-Item -LiteralPath $pluginDirectory; $directory; $directory = $directory.Parent) {
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "The staged plugin path traverses a junction or symbolic link: $directory"
        }
    }
    $stagedPlugin = Join-Path $pluginDirectory 'ExoOneVR.dll'
    if ((Get-Item -LiteralPath $stagedPlugin -ErrorAction SilentlyContinue).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'The staged plugin is a symbolic link.'
    }
    Write-InstallProgress 55 'Updating the installed VR files'
    Copy-Item -LiteralPath $Plugin -Destination $stagedPlugin
    Enable-UnityLog $target
    Get-Item -LiteralPath (Join-Path $target 'EXO ONE.exe')
    return
}

if ((Test-Path -LiteralPath $target) -and (Get-ChildItem -LiteralPath $target -Force | Select-Object -First 1)) {
    throw 'Select an empty destination for the test copy.'
}

$files = @(
    'winhttp.dll', '.doorstop_version', 'doorstop_config.ini', 'BepInEx', 'steam_appid.txt',
    'EXO ONE_Data\Plugins\x86_64\UnityOpenXR.dll', 'EXO ONE_Data\Plugins\x86_64\openxr_loader.dll',
    'EXO ONE_Data\UnitySubsystems\UnityOpenXR\UnitySubsystemsManifest.json'
)
foreach ($relativePath in $files) {
    if (Test-Path -LiteralPath (Join-Path $source $relativePath)) {
        throw "The source install already contains $relativePath. Use a clean Steam copy."
    }
}

$dependencies = Expand-VrDependencies $DependencyCache
$bep = $dependencies.BepInEx
$xr = $dependencies.OpenXR

if ($ReportProgress) {
    Write-InstallProgress 30 'Copying Steam game files'
    $copyOptions = @('/E', '/XJ', '/R:1', '/W:1', '/BYTES', '/FP', '/NC', '/NDL', '/NJH', '/NJS')
    $fileLine = '^\s*(\d+)\s+\S.*$'
    $listed = & robocopy.exe $source $target @copyOptions /L /NP
    if ($LASTEXITCODE -ge 8) { throw "Robocopy could not inspect the game files (code $LASTEXITCODE)." }
    $totalBytes = [long]0
    foreach ($line in $listed) {
        if ($line -match $fileLine) { $totalBytes += [long]$Matches[1] }
    }

    $completedBytes = [long]0
    $fileBytes = [long]0
    $lastProgress = 30
    & robocopy.exe $source $target @copyOptions | ForEach-Object {
        $copiedBytes = $completedBytes
        if ($_ -match $fileLine) {
            $completedBytes += $fileBytes
            $fileBytes = [long]$Matches[1]
            $copiedBytes = $completedBytes
            $_ | Out-Host
        } elseif ($_ -match '^\s*(\d{1,3})(?:[.,]\d+)?%\s*$') {
            $copiedBytes += [long]($fileBytes * [int]$Matches[1] / 100)
        } elseif ($_ -match '\S') {
            $_ | Out-Host
        }
        if ($totalBytes -gt 0) {
            $percent = 30 + [int][Math]::Floor(56 * [Math]::Min(1.0, $copiedBytes / $totalBytes))
            if ($percent -gt $lastProgress) {
                Write-InstallProgress $percent 'Copying Steam game files'
                $lastProgress = $percent
            }
        }
    }
} else {
    & robocopy.exe $source $target /E /XJ /R:1 /W:1 /NFL /NDL /NJH /NP | Out-Host
}
if ($LASTEXITCODE -ge 8) { throw "Robocopy exited with code $LASTEXITCODE." }

Write-InstallProgress 88 'Installing the VR plugin and runtime files'
Copy-Item -LiteralPath (Join-Path $bep 'winhttp.dll'), (Join-Path $bep '.doorstop_version'),
    (Join-Path $bep 'doorstop_config.ini'), (Join-Path $bep 'BepInEx') -Destination $target -Recurse
Enable-UnityLog $target
$native = Join-Path $target 'EXO ONE_Data\Plugins\x86_64'
Copy-Item -LiteralPath (Join-Path $xr 'package\Runtime\windows\x64\UnityOpenXR.dll'),
    (Join-Path $xr 'package\RuntimeLoaders\windows\x64\openxr_loader.dll') -Destination $native
$descriptor = New-Item -ItemType Directory -Path (Join-Path $target 'EXO ONE_Data\UnitySubsystems\UnityOpenXR') -Force
Copy-Item -LiteralPath (Join-Path $xr 'package\Runtime\UnitySubsystemsManifest.json') -Destination $descriptor.FullName
$pluginDirectory = New-Item -ItemType Directory -Path (Join-Path $target 'BepInEx\plugins\ExoOneVR') -Force
Copy-Item -LiteralPath $Plugin -Destination (Join-Path $pluginDirectory.FullName 'ExoOneVR.dll')

# Valve's local development App ID prevents Steam from relaunching its installed executable.
Set-Content -LiteralPath (Join-Path $target 'steam_appid.txt') -Value '773370' -Encoding ascii
@{ AppId = 773370; SteamBuild = '16676923'; Source = $source } | ConvertTo-Json | Set-Content -LiteralPath $marker -Encoding UTF8
Get-Item -LiteralPath (Join-Path $target 'EXO ONE.exe')
