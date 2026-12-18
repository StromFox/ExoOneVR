function Write-InstallProgress([int]$Percent, [string]$Message) {
    if ($ReportProgress) { Write-Host "EXO_SETUP_PROGRESS|$Percent|$Message" }
}

function Get-SafePath([string]$Root, [string]$RelativePath) {
    $path = [IO.Path]::GetFullPath((Join-Path $Root $RelativePath))
    if (!$path.StartsWith("$Root\", [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path is outside the install folder: $path"
    }
    for ($part = $path; $part; $part = [IO.Path]::GetDirectoryName($part)) {
        $item = Get-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "The install path crosses a junction or symbolic link: $part"
        }
    }
    $path
}

function Assert-SeparateFolders([string]$Source, [string]$Root) {
    $comparison = [StringComparison]::OrdinalIgnoreCase
    foreach ($folder in $Source, $Root) {
        if ($folder -eq [IO.Path]::GetPathRoot($folder).TrimEnd('\')) { throw 'Choose a game and VR folder below the drive root.' }
    }
    if ($Source.Equals($Root, $comparison) -or $Source.StartsWith("$Root\", $comparison) -or $Root.StartsWith("$Source\", $comparison)) {
        throw 'Choose a VR settings folder outside the Steam game folder.'
    }
}

function Assert-GameClosed([string]$Source) {
    $exe = Join-Path $Source 'EXO ONE.exe'
    if (Get-Process -Name 'EXO ONE' -ErrorAction SilentlyContinue | Where-Object { !$_.Path -or $_.Path -eq $exe }) {
        throw 'Close Exo One before changing the VR installation.'
    }
}

function Get-SteamVrFileHashes {
    # Publish the disabled configuration before the proxy, and remove the proxy first.
    [ordered]@{
        'doorstop_config.ini' = 'B8F88D4DBC349FF6E93BA7F940EDE68D99428F9B5B2B29C6DA1F41E886E74ACB'
        'EXO ONE_Data\Plugins\x86_64\UnityOpenXR.dll' = 'DE9A034E4D0E1A30C54D1D56719396F540DA02284EECFBC87ED766E6E2EC2093'
        'EXO ONE_Data\Plugins\x86_64\openxr_loader.dll' = '21159E0C94E42CE888D62DFE3050CB444274883EE739F7F7C74792B0C0288DCC'
        'EXO ONE_Data\UnitySubsystems\UnityOpenXR\UnitySubsystemsManifest.json' = '5B1A1AABA499A249F0CF36969A1991523D360A30A91C8F0935CEA34B1E6BD048'
        'winhttp.dll' = 'D3B62F4C9C3E2196EF82603C52D6B98C043A0D6C125C081FD33D7CA3798B41B8'
    }
}

function Get-SteamVrFiles {
    (Get-SteamVrFileHashes).Keys
}

function Get-SteamVrDirectories {
    'EXO ONE_Data\UnitySubsystems'
    'EXO ONE_Data\UnitySubsystems\UnityOpenXR'
}

function Read-VrRecord([string]$Path) {
    $state = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ($state.AppId -ne 773370 -or $state.SteamBuild -ne '16676923' -or $state.Source -notmatch '^(?:[A-Za-z]:\\|\\\\)' -or
        @($state.Files.PSObject.Properties).Count -ne @(Get-SteamVrFiles).Count) {
        throw 'The VR installation record could not be verified.'
    }
    foreach ($file in Get-SteamVrFiles) {
        if ($state.Files.$file -notmatch '^[0-9a-fA-F]{64}$') { throw 'The VR installation contains an invalid file record.' }
    }
    foreach ($folder in $state.Directories) {
        if ($folder -notin (Get-SteamVrDirectories)) { throw 'The VR installation contains an invalid folder record.' }
    }
    if (!$state.Core -or @($state.Core | Where-Object { $_ -notmatch '^[a-zA-Z0-9_.-]+\.(dll|xml)$' }).Count) {
        throw 'The VR installation contains an invalid BepInEx file record.'
    }
    $state
}

function Get-GameBuildHashes {
    [ordered]@{
        'EXO ONE.exe' = '20A0C00C84073F648D685E31B2759D798F2714588B6CB6974931B7934C03DA29'
        'UnityPlayer.dll' = 'C140DECA2BC7C80A283C835EFE6E3D989CF5B6B5735F695BFC0B0BF614E1544B'
        'EXO ONE_Data\Managed\Assembly-CSharp.dll' = '51E798D051628F2478FE6675A3E9ACC5124448E97EC0F282AD351B92FE899700'
    }
}

function Assert-GameBuild([string]$Source) {
    foreach ($entry in (Get-GameBuildHashes).GetEnumerator()) {
        $path = Get-SafePath $source $entry.Key
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path).Hash -ne $entry.Value) {
            throw "The game does not match the tested Steam build 16676923 ($($entry.Key))."
        }
    }
}

function Get-VrDependencySpecs {
    [ordered]@{
        'BepInEx_win_x64_5.4.23.2.zip' = @{
            Url = 'https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.2/BepInEx_win_x64_5.4.23.2.zip'
            Hash = 'F752CE4E838F4C305B9DA1404B6745F2CFF23B8BFD494F79F0C84D0A01F59B46'
        }
        'com.unity.xr.openxr-1.2.8.tgz' = @{
            Url = 'https://packages.unity.com/com.unity.xr.openxr/-/com.unity.xr.openxr-1.2.8.tgz'
            Hash = 'AAE987F49AB4AA356A7B9D1C6A9AE24ADBF927DC4E4EC8DB190B11EAB739FA3E'
        }
    }
}

function Get-VerifiedArchive($name, $url, $sha256) {
    $file = Get-SafePath $DependencyCache $name
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) {
        $download = "$file.$([Guid]::NewGuid().ToString('N')).download"
        try {
            & "$env:SystemRoot\System32\curl.exe" --fail --location --proto '=https' --proto-redir '=https' --retry 1 --connect-timeout 15 --max-time 180 --silent --show-error --output $download $url
            if ($LASTEXITCODE -ne 0) { throw "Could not download $url" }
            if ((Get-FileHash -LiteralPath $download).Hash -ne $sha256) { throw "Unexpected contents from $url" }
            [IO.File]::Move($download, $file)
        } finally {
            if ([IO.File]::Exists($download)) { [IO.File]::Delete($download) }
        }
    }
    if ((Get-FileHash -LiteralPath $file).Hash -ne $sha256) { throw "The SHA-256 does not match for $file" }
    $file
}

function Expand-VrDependencies([string]$WorkDirectory) {
    [void](New-Item -ItemType Directory -Path $DependencyCache -Force)
    Write-InstallProgress 12 'Checking the BepInEx dependency'
    $specs = Get-VrDependencySpecs
    $bepName = 'BepInEx_win_x64_5.4.23.2.zip'
    $bepArchive = Get-VerifiedArchive $bepName $specs[$bepName].Url $specs[$bepName].Hash
    Write-InstallProgress 18 'Checking the OpenXR dependency'
    $xrName = 'com.unity.xr.openxr-1.2.8.tgz'
    $xrArchive = Get-VerifiedArchive $xrName $specs[$xrName].Url $specs[$xrName].Hash
    Write-InstallProgress 24 'Preparing the VR dependencies'
    $bep = Join-Path $WorkDirectory 'bepinex'
    $xr = Join-Path $WorkDirectory 'openxr'
    Expand-Archive -LiteralPath $bepArchive -DestinationPath $bep -Force
    [void](New-Item -ItemType Directory -Path $xr -Force)
    & "$env:SystemRoot\System32\tar.exe" -xf $xrArchive -C $xr
    if ($LASTEXITCODE -ne 0) { throw "Could not extract $xrArchive" }
    @{ BepInEx = $bep; OpenXR = $xr }
}
