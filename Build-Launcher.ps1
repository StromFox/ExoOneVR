[CmdletBinding()]
param(
    [string]$Plugin = (Join-Path $PSScriptRoot 'dist\ExoOneVR.dll'),
    [string]$Version = '1.0.1'
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
    throw 'Pass a numeric major.minor.patch release version.'
}
$parsedVersion = [version]::Parse($Version)
if ($parsedVersion.Major -gt 65534 -or $parsedVersion.Minor -gt 65534 -or $parsedVersion.Build -gt 65534) {
    throw 'Each launcher version component must be at most 65534.'
}
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'launcher') -Filter '*.cs' | ForEach-Object FullName
$manifest = Join-Path $PSScriptRoot 'launcher\Launcher.manifest'
$icon = Join-Path $PSScriptRoot 'assets\Launcher.ico'
$backdrop = Join-Path $PSScriptRoot 'assets\IntroBackdrop.png'
$stager = Join-Path $PSScriptRoot 'launcher\Install-InPlace.ps1'
$payload = Join-Path $PSScriptRoot 'launcher\VrPayload.ps1'
$uninstall = Join-Path $PSScriptRoot 'launcher\Uninstall.ps1'
$library = (Get-Item -LiteralPath $Plugin).FullName
$license = Join-Path $PSScriptRoot 'LICENSE'
$outputFolder = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'dist') -Force
$output = Join-Path $outputFolder.FullName "Exo-One-VR-Launcher-$Version.exe"
$flags = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/warnaserror+', "/out:$output",
    "/win32manifest:$manifest", "/win32icon:$icon", "/resource:$backdrop,IntroBackdrop.png",
    '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Core.dll', '/r:Microsoft.CSharp.dll', '/r:System.Web.Extensions.dll',
    '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll',
    "/resource:$stager,Install-InPlace.ps1", "/resource:$payload,VrPayload.ps1", "/resource:$uninstall,Uninstall.ps1",
    "/resource:$library,ExoOneVR.dll", "/resource:$license,LICENSE") + $sources
$versionFile = Join-Path $outputFolder.FullName ("LauncherVersion-" + [guid]::NewGuid().ToString('N') + ".cs")
try {
    @(
        "using System.Reflection;"
        "[assembly: AssemblyVersion(`"$Version.0`")]"
        "[assembly: AssemblyFileVersion(`"$Version.0`")]"
        "[assembly: AssemblyInformationalVersion(`"$Version`")]"
    ) | Set-Content -LiteralPath $versionFile -Encoding ascii
    & $compiler @flags $versionFile
    if ($LASTEXITCODE -ne 0) { throw "Launcher compiler exited with code $LASTEXITCODE." }
} finally {
    if (Test-Path -LiteralPath $versionFile -PathType Leaf) { Remove-Item -LiteralPath $versionFile }
}
Get-Item -LiteralPath $output
