param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [Parameter(Mandatory)][string]$GameSourceDir,
    [string]$RecordedLaunchCsv,
    [string]$LoftSideViewCsv
)
$ErrorActionPreference = 'Stop'
$projectDir = Split-Path $PSScriptRoot -Parent
$coreDir = Join-Path $GameDir 'BepInEx\core'
$nativeDir = Join-Path $GameSourceDir 'Assets\Scripts\Craft\Parts\Modifiers\Weapons'
$nativeCombatDir = Join-Path $GameSourceDir 'Assets\Scripts\Flight\Combat'
$outputDir = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
$output = Join-Path $outputDir 'MissileGuidanceTests.exe'
$sources = @((Join-Path $projectDir 'src\MissileGuidanceMath.cs'), (Join-Path $projectDir 'src\MissileGuidancePatch.cs'),
    (Join-Path $projectDir 'src\MissilePhysicsPose.cs'), (Join-Path $projectDir 'src\MissileProximityMath.cs'),
    (Join-Path $projectDir 'src\MissileProximityPatch.cs'),
    (Join-Path $projectDir 'src\MissileInterceptExplosion.cs'),
    (Join-Path $projectDir 'src\MissileTargetLockPatch.cs'),
    (Join-Path $nativeDir 'MissileFlightPhysicsLegacy.cs'), (Join-Path $nativeDir 'IMissileFlightPhysics.cs'),
    (Join-Path $PSScriptRoot 'MissileGuidanceDoubles.cs'), (Join-Path $PSScriptRoot 'MissileGuidanceTests.cs'),
    (Join-Path $PSScriptRoot 'MissileProximityTests.cs'), (Join-Path $PSScriptRoot 'PnHeadOnProbe.cs'),
    (Join-Path $PSScriptRoot 'MissileTargetLockTests.cs'))
$sources += @('AntiRadiationSeeker', 'IMissileSeeker', 'IRSeeker', 'LaserSeeker', 'MissileSeeker',
    'RadarSeeker', 'UnguidedSeeker' | ForEach-Object { Join-Path $nativeDir "Seeker\$_.cs" })
$sources += @('ITargetLockSource', 'SignatureType', 'TargetingStyle' |
    ForEach-Object { Join-Path $nativeCombatDir "$_.cs" })
& $Csc /nologo /target:exe /optimize+ /langversion:latest /reference:System.Numerics.dll "/out:$output" "/reference:$coreDir\0Harmony.dll" @sources
if ($LASTEXITCODE -ne 0) { throw 'Missile guidance test compilation failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'MissileGuidanceTests.exe.config') -Destination "$output.config" -Force
$testArguments = @($coreDir)
if ($RecordedLaunchCsv) {
    $testArguments += (Resolve-Path -LiteralPath $RecordedLaunchCsv).Path
} else {
    Write-Host 'Running the guidance suite without a recorded launch fixture.'
    $testArguments += '-'
}
if ($LoftSideViewCsv) {
    $testArguments += $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($LoftSideViewCsv)
}
& $output @testArguments
if ($LASTEXITCODE -ne 0) { throw 'Missile guidance behavior tests failed.' }

Add-Type -Path (Join-Path $coreDir 'Mono.Cecil.dll')
$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $GameDir 'SimplePlanes 2_Data\Managed\Game.dll'))
try {
    $legacy = $game.MainModule.GetType('Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileFlightPhysicsLegacy')
    $update = @($legacy.Methods | Where-Object Name -eq 'UpdatePhysics')[0]
    $calls = @($update.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] })
    foreach ($entry in @(@('UnityEngine.Quaternion', 'RotateTowards'), @('UnityEngine.Vector3', 'RotateTowards'),
        @('Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileFlightPhysicsLegacy', 'LimitVelocity'), @('UnityEngine.Rigidbody', 'AddForceAtPosition'))) {
        if (@($calls | Where-Object { $_.Operand.DeclaringType.FullName -eq $entry[0] -and $_.Operand.Name -eq $entry[1] }).Count -ne 1) {
            throw "Native PN integration anchor changed: $($entry -join '.')"
        }
    }
    foreach ($entry in @(@($legacy.FullName, '_missile', 'Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript'),
        @($legacy.FullName, '_centerOfThrust', 'UnityEngine.Transform'), @($legacy.FullName, '_guidanceDelay', 'System.Single'),
        @($legacy.FullName, '_maxSpeedReached', 'System.Boolean'),
        @('Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript', '_lofting', 'System.Boolean'),
        @('Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript', '_loftingInitialLaunchAsl', 'System.Single'),
        @('Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript', '_loftingInitialTargetDistance', 'System.Single'),
        @('Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript', '_centerOfThrust', 'UnityEngine.Transform'))) {
        if (@($game.MainModule.GetType($entry[0]).Fields | Where-Object { $_.Name -eq $entry[1] -and $_.FieldType.FullName -eq $entry[2] }).Count -ne 1) {
            throw "Native PN private field changed: $($entry[0]).$($entry[1])"
        }
    }
    $missile = $game.MainModule.GetType('Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript')
    $explode = @($missile.Methods | Where-Object Name -eq 'OnExplode')[0]
    $positionCalls = @($explode.Body.Instructions | Where-Object {
        $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.DeclaringType.FullName -eq 'UnityEngine.Transform' -and $_.Operand.Name -eq 'get_position'
    })
    if ($positionCalls.Count -ne 2) { throw 'Native missile explosion-position call sites changed.' }
    foreach ($name in @('CheckProximityDetonation', 'get_TimeSinceLaunch', 'get_IsLocked')) {
        if (@($missile.Methods | Where-Object Name -eq $name).Count -ne 1) { throw "Native proximity method missing: $name" }
    }
    $proximity = @($missile.Methods | Where-Object Name -eq 'CheckProximityDetonation')[0]
    foreach ($name in @('get_ProximityDetonationRangeMin', 'get_ProximityDetonationRangeMax')) {
        if (@($proximity.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq $name }).Count -ne 1) {
            throw "Native proximity-radius contract changed: $name"
        }
    }
    Write-Host 'PASS: installed-game steering/propulsion/limiter, proximity/explosion anchors and all 8 private-state bindings verified.'
} finally { $game.Dispose() }
