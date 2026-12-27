param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path $PSScriptRoot -Parent) 'src/Engagement'
$core = Join-Path $GameDir 'BepInEx/core'
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$out = Join-Path $PSScriptRoot 'bin/player-reputation'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe = Join-Path $out 'PlayerReputationTests.exe'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 "/reference:$framework/netstandard.dll" `
    "/reference:$core/BepInEx.dll" "/reference:$core/0Harmony.dll" `
    "/reference:$managed/UnityEngine.CoreModule.dll" "/out:$exe" `
    "$src/../Map/ChartStanding.cs" "$src/../Map/ChartStandingPatch.cs" "$PSScriptRoot/ChartStandingTests.cs" `
    "$src/EngagementPreferences.cs" "$src/EngagementSettings.cs" "$src/AutoEngagementControlPatches.cs" `
    "$PSScriptRoot/MultiplayerStateDoubles.cs" "$src/HitReputationPatch.cs" "$PSScriptRoot/PlayerReputationTests.cs"
if ($LASTEXITCODE) { throw 'Reputation tests did not compile.' }
$runtime = Join-Path $out 'PlayerReputationTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' |
    Set-Content -LiteralPath $runtime -Encoding Ascii
& dotnet exec --runtimeconfig $runtime $exe $core $managed
if ($LASTEXITCODE) { throw 'Reputation tests failed.' }

Add-Type -LiteralPath "$core/Mono.Cecil.dll"
$game = [Mono.Cecil.ModuleDefinition]::ReadModule("$managed/Game.dll")
try {
    $method = @($game.GetType('Assets.Scripts.Multiplayer.PlayerTarget').Methods | Where-Object Name -eq 'Alert')
    if ($method.Count -ne 1 -or $method[0].Parameters[1].ParameterType.FullName -ne 'Assets.Scripts.Flight.Combat.ITargetLockSource') {
        throw 'The installed player event signature has changed.'
    }
    $calls = @($method[0].Body.Instructions.Operand | Where-Object { $_ -is [Mono.Cecil.MethodReference] })
    $writes = @($calls | Where-Object Name -eq 'SetAggressionLevel')
    if ($writes.Count -ne 1 -or $writes[0].DeclaringType.FullName -ne 'Assets.Scripts.Flight.Combat.Teams.TeamAggressionManager' -or
        $calls.Name -notcontains 'Alert' -or $calls.Name -notcontains 'NotifyTargetAlert') {
        throw 'The installed player reputation call site has changed.'
    }
    Write-Host 'PASS installed player event, notification and single reputation write'
    $direct = $game.GetType('Assets.Scripts.Multiplayer.NetworkAircraftScript').Methods | Where-Object Name -eq 'DamagePart'
    $area = $game.GetType('Assets.Scripts.Craft.AircraftScript').Methods | Where-Object Name -eq 'HandleExplosiveBlast'
    $shell = $game.GetType('Assets.Scripts.Flight.Explosions.GeneralExplosionScript').Methods | Where-Object Name -eq 'Explode'
    foreach ($entry in @($direct, $area)) {
        $updates = @($entry.Body.Instructions.Operand | Where-Object {
            $_ -is [Mono.Cecil.MethodReference] -and $_.FullName -eq $writes[0].FullName
        })
        if ($updates.Count -ne 1) { throw "Unexpected reputation write in $($entry.Name)" }
    }
    foreach ($entry in @($area, $shell)) {
        $owners = @($entry.Parameters | Where-Object {
            $_.Name -eq 'owner' -and $_.ParameterType.FullName -eq 'Assets.Scripts.Craft.AircraftScript'
        })
        if ($entry.IsStatic -or $owners.Count -ne 1) { throw "Unexpected SP2 owner in $($entry.Name)" }
    }
    if ($direct.Body.Instructions.Operand.Name -notcontains 'RpcDamageRemotePartServer' -or
        $area.Body.Instructions.Operand.Name -notcontains 'HandleExplosiveBlast' -or
        $shell.Body.Instructions.Operand.Name -notcontains 'Detonate') {
        throw 'The installed hit event sequence has changed.'
    }
    Write-Host 'PASS installed direct and area event signatures, reputation writes and original notifications'
    $rpc = @($game.GetType('Assets.Scripts.Multiplayer.NetworkAircraftScript').Methods |
        Where-Object Name -eq 'RpcLogic___RpcDamageRemotePartTarget___219172924')
    $partEvent = @($rpc.Body.Instructions.Operand | Where-Object {
        $_ -is [Mono.Cecil.MethodReference] -and $_.Name -eq 'OnDamaged' -and
            $_.DeclaringType.FullName -eq 'Assets.Scripts.Craft.Parts.PartScript'
    })
    if ($direct.IsStatic -or $direct.Parameters[0].ParameterType.FullName -ne 'System.Nullable`1<System.Int32>' -or
        $rpc.Count -ne 1 -or $rpc[0].IsStatic -or $partEvent.Count -ne 1 -or
        $rpc[0].Parameters[1].ParameterType.FullName -ne 'System.Nullable`1<System.Int32>' -or
        $rpc[0].Parameters[3].ParameterType.FullName -ne 'System.Single') {
        throw 'The installed sender or receiver event contract has changed.'
    }
    $manager = $game.GetType('Assets.Scripts.Flight.Combat.Teams.TeamAggressionManager')
    $expected = @{
        GetAggressionLevel = 'teamId1,teamId2'
        OnPlayerUnloaded = 'sender,e'
        ResetAggressionLevels = 'teamId,teamRangeId'
        UpdateAggressionLevel = 'relationshipId,aggressionLevel'
    }
    foreach ($key in $expected.Keys) {
        $entry = @($manager.Methods | Where-Object Name -eq $key)
        if ($entry.Count -ne 1 -or ($entry[0].Parameters.Name -join ',') -ne $expected[$key]) {
            throw "SP2 reputation event has changed: $key"
        }
    }
    Write-Host 'PASS installed sender, receiver, team lookup, player departure, reset and sync contracts'

    $radar = $game.GetType('Assets.Scripts.Flight.Combat.TargetingSystem')
    $player = $game.GetType('Assets.Scripts.Flight.FlightScenePlayer')
    function Assert-StandingLookup($type, [string]$methodName, [string]$targetType, [int]$count) {
        $entry = @($type.Methods | Where-Object Name -eq $methodName)
        if ($entry.Count -ne 1 -or $entry[0].IsStatic) { throw "Missing native observer in $methodName." }
        $body = $entry[0].Body.Instructions
        $found = 0
        for ($i = 1; $i -lt $body.Count; ++$i) {
            $call = $body[$i].Operand
            if ($call -isnot [Mono.Cecil.MethodReference] -or $call.Name -ne 'GetAggressionLevel' -or
                $call.DeclaringType.FullName -ne $manager.FullName) { continue }
            $id = $body[$i-1].Operand
            if ($id.Name -ne 'get_TeamId' -or $id.DeclaringType.FullName -ne $targetType) {
                throw "Team lookup stack changed in $methodName."
            }
            ++$found
        }
        if ($found -ne $count) { throw "Expected $count lookups in $methodName. Found $found." }
    }
    Assert-StandingLookup $radar 'AddTarget' 'Assets.Scripts.Flight.Combat.Target' 1
    Assert-StandingLookup $radar 'UpdateTargets' 'Assets.Scripts.Flight.Combat.Target' 2
    Assert-StandingLookup $player 'GetAlliesAndEnemies' $player.FullName 1
    $scene = $game.GetType('Assets.Scripts.Flight.FlightSceneScript')
    $left = @($scene.Methods | Where-Object Name -eq 'OnPlayerLeft')
    $changed = @($player.Methods | Where-Object Name -eq 'OnTeamChanged')
    if ($left.Count -ne 1 -or $left[0].Parameters[0].Name -ne 'player' -or
        $changed.Count -ne 1 -or $changed[0].Parameters[1].Name -ne 'e' -or
        $changed[0].Parameters[1].ParameterType.Name -ne 'TeamChangedEventArgs') {
        throw 'Flight team lifecycle signatures changed.'
    }
    $notify = $game.GetType('Assets.Scripts.Multiplayer.NetworkAircraftScript').Methods |
        Where-Object Name -eq 'NotifyTargetAlertLocal'
    $alerts = @($notify.Body.Instructions.Operand | Where-Object {
        $_ -is [Mono.Cecil.MethodReference] -and $_.Name -eq 'Alert' -and $_.DeclaringType.FullName -eq $radar.FullName
    })
    if ($alerts.Count -ne 2 -or ($alerts | Where-Object { $_.Parameters.Count -ne 1 })) {
        throw 'Alert notifications need review for new team writes.'
    }
    Write-Host 'PASS installed target creation, both radar lists, ally/enemy reads, team lifecycle and lock notification'
} finally { $game.Dispose() }
