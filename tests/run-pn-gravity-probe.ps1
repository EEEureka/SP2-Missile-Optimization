param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [Parameter(Mandatory)][string]$GameSourceDir
)
$ErrorActionPreference = 'Stop'
$projectDir = Split-Path $PSScriptRoot -Parent
$nativeDir = Join-Path $GameSourceDir 'Assets\Scripts\Craft\Parts\Modifiers\Weapons'
$nativeCombatDir = Join-Path $GameSourceDir 'Assets\Scripts\Flight\Combat'
$coreDir = Join-Path $GameDir 'BepInEx\core'
$outputDir = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
$output = Join-Path $outputDir 'PnGravityProbe.exe'
$sources = @('src\MissileGuidanceMath.cs', 'src\MissileGuidancePatch.cs', 'src\MissilePhysicsPose.cs',
    'tests\MissileGuidanceDoubles.cs', 'tests\PnGravityProbe.cs') |
    ForEach-Object { Join-Path $projectDir $_ }
$sources += (Join-Path $nativeDir 'MissileFlightPhysicsLegacy.cs'), (Join-Path $nativeDir 'IMissileFlightPhysics.cs')
$sources += @('ITargetLockSource', 'SignatureType', 'TargetingStyle' |
    ForEach-Object { Join-Path $nativeCombatDir "$_.cs" })
& $Csc /nologo /target:exe /optimize+ /langversion:latest /reference:System.Numerics.dll "/out:$output" "/reference:$coreDir\0Harmony.dll" @sources
if ($LASTEXITCODE -ne 0) { throw 'Gravity probe compilation failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'MissileGuidanceTests.exe.config') -Destination "$output.config" -Force
& $output $coreDir
if ($LASTEXITCODE -ne 0) { throw 'Gravity probe failed.' }
