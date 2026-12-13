param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$core = Join-Path $GameDir 'BepInEx/core'
$bin = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Path $bin -Force | Out-Null
$exe = Join-Path $bin 'MissileRelayTests.exe'
$sources = @('MissileRelayProtocol', 'MissileRelayHost', 'MissileRelayHooks', 'FiredMissileExplosionDamagePatch',
    'DetachedWeaponBulletDamagePatch' | ForEach-Object { Join-Path $root "src/$_.cs" })
$sources += (Join-Path $PSScriptRoot 'MissileRelayDoubles.cs'), (Join-Path $PSScriptRoot 'MissileRelayTests.cs')
foreach ($callback in 'RELEASE_CALLBACK','BETA_CALLBACK') {
    Write-Host "Relay fixture $callback"
    & $Csc /nologo /target:exe /optimize+ /langversion:latest "/define:$callback" "/reference:$core/0Harmony.dll" "/out:$exe" @sources
    if ($LASTEXITCODE -ne 0) { throw 'Relay acceptance compilation failed.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'MissileGuidanceTests.exe.config') -Destination "$exe.config" -Force
    & $exe $core
    if ($LASTEXITCODE -ne 0) { throw 'Relay acceptance failed.' }
}

Add-Type -LiteralPath (Join-Path $core 'Mono.Cecil.dll')
$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $GameDir 'SimplePlanes 2_Data/Managed/Game.dll'))
try {
    $module = $game.MainModule
    $checks = @(
        @('Assets.Scripts.Craft.Parts.Modifiers.Weapons.MissileScript', 'OnExplode', 5, 'target'),
        @('Assets.Scripts.Multiplayer.FlightSceneNetworkScript', 'CreateExplosion', 1, 'creationExplosionInfo'),
        @('Assets.Scripts.Multiplayer.FlightSceneNetworkScript', 'CreateExplosionLocal', 1, 'info'),
        @('Assets.Scripts.Craft.Parts.Modifiers.Weapons.BombScript', 'OnDamaged', 3, 'damage'),
        @('Assets.Scripts.Flight.Combat.Bullets.BulletPoolManager', 'OnBulletHit', 4, 'bullet')
    )
    foreach ($check in $checks) {
        $type = $module.GetType($check[0])
        $methods = @($type.Methods | Where-Object { $_.Name -eq $check[1] -and $_.Parameters.Count -eq $check[2] })
        if ($methods.Count -ne 1 -or $check[3] -notin $methods[0].Parameters.Name) {
            throw "The installed game no longer has the expected hook: $($check[0]).$($check[1])"
        }
    }
    $blast = $module.GetType('Assets.Scripts.Flight.Explosions.ExplosiveForceScript')
    $signature = 'Assets.Scripts.Craft.AircraftScript,UnityEngine.Rigidbody,System.Nullable`1<UnityEngine.Vector3>'
    $valid = @($signature, ($signature + ',System.Nullable`1<System.Int32>'))
    $overloads = @($blast.Methods | Where-Object { $_.Name -eq 'Detonate' -and
        (($_.Parameters | ForEach-Object { $_.ParameterType.FullName }) -join ',') -in $valid })
    if (!$overloads.Count) { throw 'No supported explosion callback in the installed game.' }
    Write-Host "PASS: $($overloads[0].FullName)"
    $relay = $module.GetType('Assets.Scripts.Multiplayer.FlightSceneNetworkScript')
    $send = @($relay.Methods | Where-Object { $_.Name -eq 'SendTargetRpc' -and $_.Parameters.Count -eq 4 })[0]
    if (-not ($send.Body.Instructions.Operand | Where-Object { $_ -is [Mono.Cecil.MethodReference] -and $_.Name -eq 'RpcServerRelay' })) {
        throw 'The client no longer uses the installed stock relay.'
    }
    $id = $module.GetType('Assets.Scripts.Multiplayer.FlightSceneClientRpcType').Fields | Where-Object { $_.HasConstant -and $_.Constant -eq 178 }
    if ($id) { throw 'The installed game now uses the plugin client message type.' }
    Write-Host 'PASS: native hook parameters, stock relay route and unoccupied message type checked against installed Game.dll.'
} finally { $game.Dispose() }
