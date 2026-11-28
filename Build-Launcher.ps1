[CmdletBinding()]
param([string]$Plugin = (Join-Path $PSScriptRoot 'dist\ExoOneVR.dll'))

$ErrorActionPreference = 'Stop'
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
$output = Join-Path $PSScriptRoot 'dist\Exo-One-VR-Launcher-1.0.0.exe'
$flags = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/warnaserror+', "/out:$output",
    "/win32manifest:$manifest", "/win32icon:$icon", "/resource:$backdrop,IntroBackdrop.png",
    '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Core.dll', '/r:Microsoft.CSharp.dll', '/r:System.Web.Extensions.dll',
    '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll',
    "/resource:$stager,Install-InPlace.ps1", "/resource:$payload,VrPayload.ps1", "/resource:$uninstall,Uninstall.ps1",
    "/resource:$library,ExoOneVR.dll", "/resource:$license,LICENSE") + $sources
& $compiler @flags
if ($LASTEXITCODE -ne 0) { throw "Launcher compiler exited with code $LASTEXITCODE." }
Get-Item -LiteralPath $output
