[CmdletBinding()]
param(
    [string]$Plugin = (Join-Path $PSScriptRoot 'dist/ExoOneVR.dll'),
    [string]$Version = '1.0.2'
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Pass a numeric major.minor.patch release version.' }
. (Join-Path $PSScriptRoot 'launcher/VrPayload.ps1')
$pluginPath = (Get-Item -LiteralPath $Plugin).FullName
$destination = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'dist') -Force
$archive = Join-Path $destination.FullName "Exo-One-VR-Proton-$Version.zip"
$payload = @{
    Version = $Version
    AppId = '773370'
    SteamBuild = '16676923'
    PluginHash = (Get-FileHash -LiteralPath $pluginPath).Hash
    Dependencies = Get-VrDependencySpecs
    GameFiles = Get-GameBuildHashes
    SharedFiles = Get-SteamVrFileHashes
} | ConvertTo-Json -Depth 5
Add-Type -AssemblyName System.IO.Compression.FileSystem
$stream = [IO.File]::Create($archive)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        $files = @{
            'install.py' = (Join-Path $PSScriptRoot 'proton/install.py')
            'steam_launch.py' = (Join-Path $PSScriptRoot 'proton/steam_launch.py')
            'launcher.py' = (Join-Path $PSScriptRoot 'proton/launcher.py')
            'Exo One VR.desktop' = (Join-Path $PSScriptRoot 'proton/Exo One VR.desktop')
            'IntroBackdrop.png' = (Join-Path $PSScriptRoot 'assets/IntroBackdrop.png')
            'README.md' = (Join-Path $PSScriptRoot 'docs/Proton.md')
            'Dependencies.md' = (Join-Path $PSScriptRoot 'docs/Dependencies.md')
            'LICENSE' = (Join-Path $PSScriptRoot 'LICENSE')
            'ExoOneVR.dll' = $pluginPath
        }
        foreach ($file in $files.GetEnumerator()) {
            $entry = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.Value, $file.Key)
            if ($file.Key -like '*.desktop') { $entry.ExternalAttributes = 0x81ed0000 }
        }
        $writer = [IO.StreamWriter]::new($zip.CreateEntry('payload.json').Open())
        try { $writer.WriteLine($payload) }
        finally { $writer.Dispose() }
    }
    finally { $zip.Dispose() }
}
finally { $stream.Dispose() }

# Mark the launcher entry as Unix so Linux extractors restore its executable bit.
$stream = [IO.File]::Open($archive, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite)
try {
    $reader = [IO.BinaryReader]::new($stream)
    $stream.Position = $stream.Length - 22
    if ($reader.ReadUInt32() -ne 0x06054b50) { throw 'Invalid Proton ZIP directory.' }
    $stream.Position += 6
    $count = $reader.ReadUInt16()
    $stream.Position += 4
    $stream.Position = $reader.ReadUInt32()
    for ($i = 0; $i -lt $count; $i++) {
        $entry = $stream.Position
        if ($reader.ReadUInt32() -ne 0x02014b50) { throw 'Invalid Proton ZIP entry.' }
        $stream.Position = $entry + 28
        $nameLength = $reader.ReadUInt16()
        $extraLength = $reader.ReadUInt16()
        $commentLength = $reader.ReadUInt16()
        $stream.Position = $entry + 46
        $name = [Text.Encoding]::UTF8.GetString($reader.ReadBytes($nameLength))
        if ($name -eq 'Exo One VR.desktop') {
            $stream.Position = $entry + 5
            $stream.WriteByte(3)
        }
        $stream.Position = $entry + 46 + $nameLength + $extraLength + $commentLength
    }
}
finally { $stream.Dispose() }
Get-Item -LiteralPath $archive
