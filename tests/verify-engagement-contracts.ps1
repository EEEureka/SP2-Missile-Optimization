param(
    [Parameter(Mandatory)][string]$GameDir
)

$ErrorActionPreference = 'Stop'

# Verify every Harmony patch target and reflected member the auto-engagement feature depends on.
# Cecil is used so Game.dll is inspected without loading it into the host process.

$cecil = Join-Path $GameDir 'BepInEx\core\Mono.Cecil.dll'
$game = Join-Path $GameDir 'SimplePlanes 2_Data\Managed\Game.dll'
foreach ($file in @($cecil, $game)) {
    if (-not (Test-Path -LiteralPath $file)) { throw "Missing: $file" }
}

Add-Type -Path $cecil
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($game)
$module = $asm.MainModule

$failures = 0
function Check($condition, $message) {
    if ($condition) {
        Write-Host "  ok   $message"
    } else {
        Write-Host "  FAIL $message"
        $script:failures++
    }
}

function Get-TypeDef($name) {
    $type = $module.GetType($name)
    if ($null -eq $type) { throw "Type not found: $name" }
    return $type
}

function Has-Method($type, $name, $parameterCount) {
    foreach ($method in $type.Methods) {
        if ($method.Name -eq $name -and $method.Parameters.Count -eq $parameterCount) { return $true }
    }
    return $false
}

function Has-Field($type, $name) {
    foreach ($field in $type.Fields) {
        if ($field.Name -eq $name) { return $true }
    }
    return $false
}

function Has-Property($type, $name) {
    foreach ($property in $type.Properties) {
        if ($property.Name -eq $name) { return $true }
    }
    return $false
}

function Has-Event($type, $name) {
    foreach ($event in $type.Events) {
        if ($event.Name -eq $name) { return $true }
    }
    return $false
}

# Inherited members live on the base type; walk the chain until it resolves.
function Has-PropertyInherited($type, $name) {
    $current = $type
    while ($null -ne $current) {
        foreach ($property in $current.Properties) {
            if ($property.Name -eq $name) { return $true }
        }
        $base = $current.BaseType
        if ($null -eq $base) { return $false }
        $current = $base.Resolve()
    }
    return $false
}

Write-Host "Harness compatibility"

$seeker = Get-TypeDef 'Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker.MissileSeeker'
Check (Has-Method $seeker 'AcquireTarget' 3) 'MissileSeeker.AcquireTarget(TargetingSystem, TrackedTarget, float)'
Check (Has-Property $seeker 'Missile') 'MissileSeeker.Missile'
Check (Has-Method $seeker 'MaintainLock' 0) 'MissileSeeker.MaintainLock()'
Check (Has-Method $seeker 'CanFire' 2) 'MissileSeeker.CanFire(TargetingSystem, TrackedTarget)'

$playerTarget = Get-TypeDef 'Assets.Scripts.Multiplayer.PlayerTarget'
Check (Has-Method $playerTarget 'Alert' 3) 'PlayerTarget.Alert(bool, ITargetLockSource, TrackedTarget)'

$aggression = Get-TypeDef 'Assets.Scripts.Flight.Combat.Teams.TeamAggressionManager'
Check (Has-Method $aggression 'SetAggressionLevel' 3) 'TeamAggressionManager.SetAggressionLevel(ushort, ushort, AggressionLevel)'
Check (Has-Method $aggression 'GetAggressionLevel' 2) 'TeamAggressionManager.GetAggressionLevel(ushort, ushort)'

$missileSystem = Get-TypeDef 'Assets.Scripts.Flight.Combat.MissileWeaponSystem'
Check (Has-Method $missileSystem 'ProcessTarget' 2) 'MissileWeaponSystem.ProcessTarget(TrackedTarget, float)'
Check (Has-Method $missileSystem 'Fire' 1) 'MissileWeaponSystem.Fire(TrackedTarget)'
Check (Has-Field $missileSystem '_firedContinuousMissiles') 'MissileWeaponSystem._firedContinuousMissiles'
Check (Has-Field $missileSystem '_fireTime') 'MissileWeaponSystem._fireTime'
Check (Has-Field $missileSystem '_activeMissile') 'MissileWeaponSystem._activeMissile'
Check (Has-Field $missileSystem '_activeWeapon') 'MissileWeaponSystem._activeWeapon'

$weaponSystem = Get-TypeDef 'Assets.Scripts.Flight.Combat.WeaponSystem'
Check (Has-Field $weaponSystem '_time') 'WeaponSystem._time'

$targeting = Get-TypeDef 'Assets.Scripts.Flight.Combat.TargetingSystem'
Check (Has-Method $targeting 'FireWeapon' 0) 'TargetingSystem.FireWeapon()'
Check (Has-Method $targeting 'SelectWeaponSystem' 1) 'TargetingSystem.SelectWeaponSystem(WeaponSystem)'
Check (Has-Event $targeting 'MissileFired') 'TargetingSystem.MissileFired event'
Check (Has-Property $targeting 'Targets') 'TargetingSystem.Targets'
Check (Has-Property $targeting 'WeaponSystems') 'TargetingSystem.WeaponSystems'
Check (Has-Property $targeting 'SelectedWeaponSystem') 'TargetingSystem.SelectedWeaponSystem'
Check (Has-Property $targeting 'CurrentTrackedTarget') 'TargetingSystem.CurrentTrackedTarget'

$missileScript = Get-TypeDef 'Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript'
Check (Has-Property $missileScript 'MaxRange') 'MissileScript.MaxRange'
Check (Has-Property $missileScript 'MinRange') 'MissileScript.MinRange'
Check (Has-PropertyInherited $missileScript 'CurrentTarget') 'MissileScript.CurrentTarget (inherited)'

$lifecycle = Get-TypeDef 'Assets.Scripts.Flight.Combat.TargetRegistry'
Check (Has-Method $lifecycle 'RegisterTarget' 1) 'TargetRegistry.RegisterTarget(Target)'
Check (Has-Field $lifecycle 'TargetDied') 'TargetRegistry.TargetDied'
Check (Has-Field $lifecycle 'TargetRegistered') 'TargetRegistry.TargetRegistered'
Check (Has-Field $lifecycle 'TargetUnregistered') 'TargetRegistry.TargetUnregistered'

$missileScript = Get-TypeDef 'Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript'
Check (Has-Property $missileScript 'TargetingStyle') 'MissileScript.TargetingStyle'
Check (Has-PropertyInherited $missileScript 'OutOfFuel') 'MissileScript.OutOfFuel'
Check (Has-PropertyInherited $missileScript 'Detonated') 'MissileScript.Detonated'

$missileData = Get-TypeDef 'Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileData'
Check (Has-Property $missileData 'MaxSpeed') 'MissileData.MaxSpeed'
Check (Has-Property $missileData 'MaxHeadingAngleAdjustmentRate') 'MissileData.MaxHeadingAngleAdjustmentRate'
Check (Has-Property $missileData 'MaxThrustVectoringRate') 'MissileData.MaxThrustVectoringRate'
Check (Has-Property $missileData 'ProximityDetonationRangeMax') 'MissileData.ProximityDetonationRangeMax'
Check (Has-Property $missileData 'MaxFuelTime') 'MissileData.MaxFuelTime'

$targetType = Get-TypeDef 'Assets.Scripts.Flight.Combat.Target'
Check (Has-Method $targetType 'GetBreakLockProbability' 1) 'Target.GetBreakLockProbability(SignatureType)'

$asm.Dispose()

if ($failures -gt 0) {
    Write-Host "ENGAGEMENT CONTRACTS FAILED: $failures"
    exit 1
}

Write-Host 'Engagement contracts verified.'
exit 0
