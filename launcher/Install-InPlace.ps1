[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$GamePath,
    [Parameter(Mandatory)][string]$InstallRoot,
    [Parameter(Mandatory)][string]$WorkDirectory,
    [Parameter(Mandatory)][string]$Plugin,
    [switch]$ReportProgress
)

$ErrorActionPreference = 'Stop'
trap {
    Write-Host "EXO_SETUP_ERROR|$($_.Exception.Message)"
    exit 1
}
. (Join-Path $PSScriptRoot 'VrPayload.ps1')
$source = [IO.Path]::GetFullPath($GamePath).TrimEnd('\')
$root = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
Assert-SeparateFolders $source $root
Write-InstallProgress 5 'Verifying the Steam game build'
$game = [IO.DirectoryInfo]::new($source)
$steamApps = $game.Parent.Parent
if ($game.Parent.Name -ne 'common' -or $steamApps.Name -ne 'steamapps') {
    throw 'Choose the Exo One folder in your Steam library.'
}
$appManifest = Get-SafePath $steamApps.FullName 'appmanifest_773370.acf'
if (!(Test-Path -LiteralPath $appManifest -PathType Leaf)) { throw 'Steam has no installation record for Exo One here.' }
$app = Get-Content -LiteralPath $appManifest -Raw
$gameName = [Regex]::Escape($game.Name)
if ($app -notmatch '(?m)^\s*"appid"\s+"773370"' -or $app -notmatch "(?m)^\s*`"installdir`"\s+`"$gameName`"") {
    throw 'This folder does not match the Exo One installation recorded by Steam.'
}
if ($app -notmatch '(?m)^\s*"buildid"\s+"16676923"') {
    $build = [Regex]::Match($app, '(?m)^\s*"buildid"\s+"([^"]+)"').Groups[1].Value
    throw "Steam build $build is unsupported. This release requires build 16676923."
}
Assert-GameBuild $source
Assert-GameClosed $source
$null = Get-Item -LiteralPath $Plugin
$record = Get-SafePath $root 'in-place.json'
$localBep = Get-SafePath $root 'BepInEx'
$DependencyCache = Get-SafePath $root 'Dependencies'
$hashes = Get-SteamVrFileHashes
$files = @($hashes.Keys)
$directories = Get-SteamVrDirectories
$state = $null
if (Test-Path -LiteralPath $record) {
    $state = Read-VrRecord $record
    if ($state.Source -ne $source) { throw 'Uninstall VR from the previous Steam folder before selecting a new one.' }
}
$existing = @()
foreach ($relative in $files) {
    $destination = Get-SafePath $source $relative
    if ($state -and $state.Files.$relative -ne $hashes[$relative]) {
        throw 'Uninstall the previous in-place VR version before installing this one.'
    }
    if (!(Test-Path -LiteralPath $destination)) { continue }
    if (!(Test-Path -LiteralPath $destination -PathType Leaf) -or (Get-FileHash -LiteralPath $destination).Hash -ne $hashes[$relative]) {
        throw "The existing $relative differs from the Exo One VR file. Setup left it in place."
    }
    $existing += $relative
}
if (!$state -and $existing.Count -gt 0 -and $existing.Count -ne $files.Count) {
    throw 'Only part of the VR setup was found. Use the Windows profile that installed it to repair or uninstall Exo One VR.'
}
if (!$state -and $existing.Count -eq $files.Count) {
    Write-InstallProgress 9 'Found an existing Exo One VR installation'
}
$pluginTarget = Get-SafePath $root 'BepInEx\plugins\ExoOneVR\ExoOneVR.dll'
$recoveringLocalFiles = !$state -and (Test-Path -LiteralPath $localBep)
if ($recoveringLocalFiles -and (!(Test-Path -LiteralPath $pluginTarget -PathType Leaf) -or
    (Get-FileHash -LiteralPath $pluginTarget).Hash -ne (Get-FileHash -LiteralPath $Plugin).Hash)) {
    throw 'The VR settings folder already contains another BepInEx installation.'
}
foreach ($relative in $directories) {
    $directory = Get-SafePath $source $relative
    if ((Test-Path -LiteralPath $directory) -and !(Test-Path -LiteralPath $directory -PathType Container)) {
        throw "Setup cannot create $relative because a file occupies that path."
    }
}
$null = Get-Item -LiteralPath (Get-SafePath $source 'EXO ONE_Data\Plugins\x86_64')

$dependencies = Expand-VrDependencies $WorkDirectory
$bep = $dependencies.BepInEx
$xr = $dependencies.OpenXR
$doorstop = Join-Path $bep 'doorstop_config.ini'
$config = [IO.File]::ReadAllText($doorstop)
$config = [Regex]::Replace($config, '(?m)^enabled[ \t]*=[ \t]*true[ \t]*(?=\r?$)', 'enabled = false')
if ($config -notmatch '(?m)^enabled = false\r?$') { throw 'Could not disable Doorstop for regular Steam launches.' }
[IO.File]::WriteAllText($doorstop, $config)
$payloadPaths = @(
    $doorstop
    (Join-Path $xr 'package\Runtime\windows\x64\UnityOpenXR.dll')
    (Join-Path $xr 'package\RuntimeLoaders\windows\x64\openxr_loader.dll')
    (Join-Path $xr 'package\Runtime\UnitySubsystemsManifest.json')
    (Join-Path $bep 'winhttp.dll')
)
for ($index = 0; $index -lt $files.Count; $index++) {
    $relative = $files[$index]
    if ((Get-FileHash -LiteralPath $payloadPaths[$index]).Hash -ne $hashes[$relative]) {
        throw "The prepared payload does not match this release: $relative"
    }
}
Assert-GameClosed $source
$core = @(Get-ChildItem -LiteralPath (Join-Path $bep 'BepInEx\core') -File)
$managed = @($core | ForEach-Object {
    @{ Source = $_.FullName; Destination = Get-SafePath $root ('BepInEx\core\' + $_.Name) }
})
$managed += @{ Source = $Plugin; Destination = $pluginTarget }
$localWrites = @($managed | Where-Object {
    $target = $_.Destination
    if (!(Test-Path -LiteralPath $target)) { return $true }
    if ((Test-Path -LiteralPath $target -PathType Leaf) -and
        (Get-FileHash -LiteralPath $target).Hash -eq (Get-FileHash -LiteralPath $_.Source).Hash) { return $false }
    if ($recoveringLocalFiles) { throw "The existing VR settings folder contains a different $([IO.Path]::GetFileName($target))." }
    $true
})
if (!$state) {
    $newDirectories = @($directories | Where-Object { !(Test-Path -LiteralPath (Join-Path $source $_)) })
    $transaction = Join-Path $WorkDirectory 'in-place.json'
    @{ AppId = 773370; SteamBuild = '16676923'; Source = $source; Files = $hashes; Directories = $newDirectories; Core = @($core.Name) } |
        ConvertTo-Json | Set-Content -LiteralPath $transaction -Encoding UTF8
    # Record ownership before publishing files so an interrupted setup can be resumed or removed.
    [IO.File]::Move($transaction, $record)
}

Write-InstallProgress 55 'Installing the VR plugin'
foreach ($item in $localWrites) {
    $target = $item.Destination
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy($item.Source, $target, ($null -ne $state))
}

if ($existing.Count -eq $files.Count) {
    Write-InstallProgress 80 'Keeping the existing VR files'
} else {
    Write-InstallProgress 80 'Adding OpenXR support to the Steam installation'
}
foreach ($relative in $directories) {
    [void][IO.Directory]::CreateDirectory((Get-SafePath $source $relative))
}
for ($index = 0; $index -lt $files.Count; $index++) {
    $relative = $files[$index]
    $target = Get-SafePath $source $relative
    if ([IO.File]::Exists($target)) {
        if ((Get-FileHash -LiteralPath $target).Hash -ne $hashes[$relative]) { throw "The existing file changed during setup: $relative" }
    } else {
        [IO.File]::Copy($payloadPaths[$index], $target, $false)
    }
}
