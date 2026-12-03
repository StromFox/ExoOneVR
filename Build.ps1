[CmdletBinding()]
param(
    [string]$GamePath = (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 773370' -ErrorAction SilentlyContinue).InstallLocation,
    [string]$BepInExPath = (Join-Path $PSScriptRoot '.work\bepinex')
)

$ErrorActionPreference = 'Stop'
if (!$GamePath) { throw 'Pass -GamePath pointing to the installed Steam copy of Exo One.' }
$managed = Join-Path $GamePath 'EXO ONE_Data\Managed'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$references = @('BepInEx', '0Harmony') | ForEach-Object { Join-Path $BepInExPath "BepInEx\core\$_.dll" }
$references += @('mscorlib', 'System', 'System.Core', 'netstandard', 'UnityEngine', 'UnityEngine.CoreModule',
    'UnityEngine.XRModule', 'UnityEngine.VRModule', 'UnityEngine.SubsystemsModule', 'UnityEngine.UIModule',
    'UnityEngine.InputLegacyModule', 'UnityEngine.ImageConversionModule', 'UnityEngine.VideoModule', 'UnityEngine.ParticleSystemModule',
    'UnityEngine.PhysicsModule', 'UnityEngine.TextRenderingModule',
    'UnityEngine.UI', 'Unity.Postprocessing.Runtime', 'Assembly-CSharp', 'Cinemachine', 'Rewired_Core') |
    ForEach-Object { Join-Path $managed "$_.dll" }
foreach ($file in @($compiler) + $references) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing build dependency $file" }
}

$out = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'dist') -Force
$dll = Join-Path $out.FullName 'ExoOneVR.dll'
$flags = @('/noconfig', '/nologo', '/nostdlib+', '/target:library', '/optimize+', '/warnaserror+', "/out:$dll")
$flags += "/resource:$(Join-Path $PSScriptRoot 'assets\IntroBackdrop.png'),ExoOneVR.IntroBackdrop.png"
$flags += "/resource:$(Join-Path $PSScriptRoot 'assets\MenuPlanet.mp4'),ExoOneVR.MenuPlanet.mp4"
$flags += $references | ForEach-Object { "/reference:$_" }
$flags += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object FullName
& $compiler @flags
if ($LASTEXITCODE -ne 0) { throw "Compiler exited with code $LASTEXITCODE." }
Get-Item -LiteralPath $dll
