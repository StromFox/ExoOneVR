[CmdletBinding()]
param([string]$Version = '1.0.1')

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Pass a numeric major.minor.patch release version.' }
$destination = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'dist') -Force
$archive = Join-Path $destination "StromFox-Exo-One-VR-$Version-source.zip"
$files = @('.gitignore', 'LICENSE', 'README.md', 'Build.ps1', 'Build-Launcher.ps1', 'Build-Proton.ps1', 'Build-SourceArchive.ps1',
    'Stage-TestCopy.ps1', 'docs/Architecture.md', 'docs/Dependencies.md', 'assets/MenuBackdrop.png', 'assets/IntroBackdrop.png',
    'assets/Launcher.ico', 'assets/InGameTitle.png', 'assets/KoFiSupport.png', 'assets/MenuPlanet.mp4',
    'tools/DrawMenuBackdrop.py', 'tools/DrawLauncherIcon.py',
    'launcher/Launcher.manifest', 'launcher/LauncherWindow.cs', 'launcher/IntroMusic.cs', 'launcher/Program.cs', 'launcher/Install-InPlace.ps1',
    'launcher/VrPayload.ps1', 'launcher/Uninstall.ps1', 'launcher/ReleaseUpdate.cs', 'launcher/UpdateWindow.cs',
    'proton/install.py', 'proton/steam_launch.py', 'proton/launcher.py', 'proton/Exo One VR.desktop', 'docs/Proton.md')
$files += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object { 'src/' + $_.Name }

# Create entries explicitly so hidden files such as .gitignore are included.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stream = [IO.File]::Open($archive, [IO.FileMode]::Create)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($file in $files) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $PSScriptRoot $file), $file)
        }
    }
    finally { $zip.Dispose() }
}
finally { $stream.Dispose() }
Get-Item -LiteralPath $archive
