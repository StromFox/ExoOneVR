[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$InstallRoot,
    [int]$LauncherProcessId,
    [switch]$NoShortcuts,
    [switch]$Quiet,
    [switch]$RemoveScript
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'VrPayload.ps1')
$root = [IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
$comparison = [StringComparison]::OrdinalIgnoreCase
$mutex = [Threading.Mutex]::new($false, 'Local\StromFox.ExoOneVR.Setup')
$locked = $false

function Remove-EmptyDirectory([string]$Path) {
    if ([IO.Directory]::Exists($Path) -and !([IO.Directory]::EnumerateFileSystemEntries($Path) | Select-Object -First 1)) {
        [IO.Directory]::Delete($Path)
    }
}

try {
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Close the other Exo One VR installer or uninstaller first.' }
    if ($LauncherProcessId) {
        $launcherProcess = Get-Process -Id $LauncherProcessId -ErrorAction SilentlyContinue
        if ($launcherProcess -and !$launcherProcess.WaitForExit(15000)) { throw 'Close the launcher before uninstalling.' }
    }

    $marker = Get-SafePath $root 'in-place.json'
    $recovery = Get-SafePath $root 'uninstalling-in-place.json'
    $resume = [IO.File]::Exists($recovery)
    if (!$resume -and ![IO.File]::Exists($marker)) { throw 'The in-place VR installation could not be found.' }
    $state = Read-VrRecord $(if ($resume) { $recovery } else { $marker })
    $source = [IO.Path]::GetFullPath($state.Source).TrimEnd('\')
    Assert-SeparateFolders $source $root
    Assert-GameClosed $source

    $steamFiles = @(Get-SteamVrFiles)
    [Array]::Reverse($steamFiles)
    foreach ($relative in $steamFiles) {
        $file = Get-SafePath $source $relative
        if ((Test-Path -LiteralPath $file) -and
            (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-FileHash -LiteralPath $file).Hash -ne $state.Files.$relative)) {
            throw "Uninstall found a changed file and left it in place: $relative"
        }
    }
    $ownedDirectories = @($state.Directories | Sort-Object Length -Descending | ForEach-Object { Get-SafePath $source $_ })
    $backups = @('BepInEx\config', 'BepInEx\diagnostics' | ForEach-Object { Get-SafePath $root $_ })
    $launcher = Get-SafePath $root 'Exo One VR Launcher.exe'
    $localFiles = @(
        'Exo One VR Launcher.exe'
        'version.txt'
        'setup.log'
        'output_log.txt'
        'LICENSE.txt'
        'BepInEx\LogOutput.log'
        'BepInEx\ErrorLog.log'
        'BepInEx\cache\chainloader_typeloader.dat'
        'BepInEx\cache\harmony_interop_cache.dat'
        'BepInEx\cache\ExoOneVR-MenuPlanet.mp4'
        'BepInEx\plugins\ExoOneVR\ExoOneVR.dll'
        'Dependencies\BepInEx_win_x64_5.4.23.2.zip'
        'Dependencies\com.unity.xr.openxr-1.2.8.tgz'
        'Dependencies\vgmstream-r2168-win64.zip'
        Get-ChildItem -LiteralPath $root -Filter 'Update-*.exe' -File | Where-Object {
            $_.Name -cmatch '^Update-[a-f0-9]{32}\.exe$' -and
            [Diagnostics.FileVersionInfo]::GetVersionInfo((Get-SafePath $root $_.Name)).ProductName -eq 'Exo One VR'
        } | ForEach-Object Name
        $state.Core | ForEach-Object { 'BepInEx\core\' + $_ }
    ) | ForEach-Object { Get-SafePath $root $_ }
    $localFolders = @('BepInEx\plugins\ExoOneVR', 'BepInEx\plugins', 'BepInEx\patchers', 'BepInEx\core',
        'BepInEx\cache', 'BepInEx', 'Dependencies') | ForEach-Object { Get-SafePath $root $_ }
    Assert-GameClosed $source
    if (!$resume) { [IO.File]::Move($marker, $recovery) }

    foreach ($relative in $steamFiles) {
        $file = Get-SafePath $source $relative
        if ([IO.File]::Exists($file)) {
            if ((Get-FileHash -LiteralPath $file).Hash -ne $state.Files.$relative) { throw "The existing file changed during uninstall: $relative" }
            Remove-Item -LiteralPath $file -Force
        }
    }
    foreach ($folder in $ownedDirectories) { Remove-EmptyDirectory $folder }

    $backup = $null
    foreach ($item in $backups) {
        if (!(Test-Path -LiteralPath $item)) { continue }
        if (!$backup) {
            $backup = Get-SafePath $root ('Saved\' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 6))
            [void][IO.Directory]::CreateDirectory($backup)
        }
        Move-Item -LiteralPath $item -Destination $backup
    }

    if (!$NoShortcuts) {
        $shell = New-Object -ComObject WScript.Shell
        foreach ($place in 'DesktopDirectory', 'Programs') {
            $folder = [Environment]::GetFolderPath($place)
            if (!$folder) { continue }
            foreach ($name in 'Exo One VR.lnk', 'Exo One VR - StromFox.lnk') {
                $shortcut = Join-Path $folder $name
                if ((Test-Path -LiteralPath $shortcut -PathType Leaf) -and
                    [string]::Equals($shell.CreateShortcut($shortcut).TargetPath, $launcher, $comparison)) {
                    Remove-Item -LiteralPath $shortcut -Force
                }
            }
        }
    }
    foreach ($file in $localFiles) {
        if ([IO.File]::Exists($file)) { Remove-Item -LiteralPath $file -Force }
    }
    foreach ($folder in $localFolders) { Remove-EmptyDirectory $folder }
    Remove-Item -LiteralPath $recovery -Force
    Remove-EmptyDirectory $root
    if (!$Quiet) {
        Add-Type -AssemblyName System.Windows.Forms
        $message = 'Exo One VR was removed.'
        if ($backup) { $message += "`n`nVR settings and captures were saved to:`n$backup" }
        [void][Windows.Forms.MessageBox]::Show($message, 'Exo One VR Uninstall', 'OK', 'Information')
    }
} catch {
    if ($Quiet) { throw }
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Exo One VR Uninstall', 'OK', 'Error')
    exit 1
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
    if ($RemoveScript -and $PSCommandPath -and
        [IO.Path]::GetFileName($PSScriptRoot) -match '^ExoOneVR-Uninstall-[0-9a-f]{32}$' -and
        [string]::Equals([IO.Path]::GetDirectoryName($PSScriptRoot), [IO.Path]::GetTempPath().TrimEnd('\'), $comparison)) {
        foreach ($name in 'Uninstall.ps1', 'VrPayload.ps1') {
            Remove-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Force -ErrorAction SilentlyContinue
        }
        Remove-EmptyDirectory $PSScriptRoot
    }
}
