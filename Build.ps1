param(
    [Parameter(Mandatory=$true)][string]$Game
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Game).Path
$managed = Join-Path $root 'Wish Upon A Llama_Data\Managed'
$core = Join-Path $root 'BepInEx\core\BepInEx.dll'
$refs = Get-ChildItem -LiteralPath $managed -Filter '*.dll' |
    Where-Object Name -Match '^UnityEngine.*\.dll$|^Unity\.(TextMeshPro|InputSystem)\.dll$|^netstandard\.dll$'
$references = foreach ($ref in $refs) { '/r:' + $ref.FullName }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:library "/out:$PSScriptRoot\Essentials.dll" "/r:$core" "/r:$root\BepInEx\core\0Harmony.dll" $references "$PSScriptRoot\Essentials.cs" "$PSScriptRoot\InputEditor.cs"
if ($LASTEXITCODE) { throw "Build failed ($LASTEXITCODE)" }

& $compiler /nologo /target:library "/out:$PSScriptRoot\Essentials.Startup.dll" "/r:$core" "/r:$root\BepInEx\core\0Harmony.dll" "/r:$root\BepInEx\core\Mono.Cecil.dll" "$PSScriptRoot\StartupLog.cs"
if ($LASTEXITCODE) { throw "Startup build failed ($LASTEXITCODE)" }
