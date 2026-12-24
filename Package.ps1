param([Parameter(Mandatory=$true)][string]$Game)

$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\Build.ps1" -Game $Game
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files = [ordered]@{
    'manifest.json' = 'Thunderstore\manifest.json'
    'README.md' = 'Thunderstore\README.md'
    'icon.png' = 'Thunderstore\icon.png'
    'BepInEx/patchers/Essentials.Startup.dll' = 'Essentials.Startup.dll'
    'BepInEx/plugins/ModdingEssentials/Essentials.dll' = 'Essentials.dll'
    'BepInEx/plugins/ModdingEssentials/LICENSE' = 'LICENSE'
}
$manifest = Get-Content "$PSScriptRoot\Thunderstore\manifest.json" -Raw | ConvertFrom-Json
$name = "hiccup-$($manifest.name)-$($manifest.version_number).zip"
$folder = New-Item -ItemType Directory -Force -Path "$PSScriptRoot\bin"
$temp = Join-Path $folder.FullName ([IO.Path]::GetRandomFileName())
$zip = [IO.Compression.ZipFile]::Open($temp, 'Create')
try {
    foreach ($file in $files.GetEnumerator()) {
        $path = Join-Path $PSScriptRoot $file.Value
        $entry = $zip.CreateEntry($file.Key)
        $entry.LastWriteTime = [DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
        $bytes = [IO.File]::ReadAllBytes($path)
        $stream = $entry.Open()
        try { $stream.Write($bytes, 0, $bytes.Length) }
        finally { $stream.Dispose() }
    }
}
finally { $zip.Dispose() }
Move-Item -LiteralPath $temp -Destination (Join-Path $folder.FullName $name) -Force
