param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)

$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'SimplePlanes 2_Data\Managed'
$core = Join-Path $GameDir 'BepInEx\core'
$referenceNames = @(
    'mscorlib.dll', 'netstandard.dll', 'System.dll', 'System.Core.dll', 'System.Runtime.dll',
    'System.Xml.dll', 'System.Xml.Linq.dll',
    'Game.dll', 'Jundroo.Common.dll', 'Jundroo.Packages.dll', 'FishNet.Runtime.dll',
    'Unity.Collections.dll', 'Unity.Mathematics.dll', 'Unity.RenderPipelines.Universal.Runtime.dll',
    'Unity.RenderPipelines.Core.Runtime.dll'
)
$references = @($referenceNames | ForEach-Object { Join-Path $managed $_ })
$references += @(Get-ChildItem -LiteralPath $managed -Filter 'UnityEngine*.dll' -File | Select-Object -ExpandProperty FullName)
$references += (Join-Path $core 'BepInEx.dll'), (Join-Path $core '0Harmony.dll')
$atlas = Join-Path $PSScriptRoot 'assets\missile-smoke-puffs.png'
foreach ($file in @($Csc, $atlas) + $references) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file missing: $file" }
}

$bin = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null
$output = Join-Path $bin 'SP2MissileOptimization.dll'
$arguments = @('/nologo', '/target:library', '/optimize+', '/deterministic+', '/langversion:7.3', '/nostdlib+',
    "/pathmap:$PSScriptRoot=.", "/out:$output", "/resource:$atlas,SP2MissileSmoke.Puffs.png")
$arguments += @($references | ForEach-Object { "/reference:$_" })
$arguments += (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File -Recurse | Sort-Object FullName).FullName
& $Csc @arguments
if ($LASTEXITCODE -ne 0) { throw "Missile Optimization build failed: $LASTEXITCODE" }
Write-Host "Built: $output"
Write-Host "SHA256: $((Get-FileHash -LiteralPath $output).Hash)"
