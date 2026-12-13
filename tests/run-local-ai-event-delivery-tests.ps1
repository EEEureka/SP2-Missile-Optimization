param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [Parameter(Mandatory)][string]$GameSourceDir
)

$ErrorActionPreference = 'Stop'
$core = Join-Path $GameDir 'BepInEx/core'
$out = Join-Path $PSScriptRoot 'bin/local-ai-events'
$null = New-Item -ItemType Directory -Path $out -Force
$exe = Join-Path $out 'LocalAiEventDeliveryTests.exe'
$files = @(
    "$PSScriptRoot/../src/Engagement/LocalAiEventDelivery.cs"
    "$PSScriptRoot/MissileRelayDoubles.cs"
    "$PSScriptRoot/LocalAiEventDeliveryTests.cs"
    "$GameSourceDir/Assets/Scripts/Multiplayer/ExplosionBatcher.cs"
)
& $Csc /nologo /target:exe /optimize+ /langversion:latest "/reference:$core/0Harmony.dll" "/out:$exe" @files
if ($LASTEXITCODE) { throw 'Event delivery tests failed to compile.' }
Copy-Item -LiteralPath "$PSScriptRoot/MissileGuidanceTests.exe.config" -Destination "$exe.config" -Force
& $exe $core
if ($LASTEXITCODE) { throw 'Event delivery tests failed.' }

Add-Type -LiteralPath "$core/Mono.Cecil.dll"
$game = [Mono.Cecil.ModuleDefinition]::ReadModule("$GameDir/SimplePlanes 2_Data/Managed/Game.dll")
try {
    foreach ($hook in @(
        @('Craft.Parts.Modifiers.Weapons.MissileScript', 'OnExplode', 'target'),
        @('Multiplayer.FlightSceneNetworkScript', 'CreateExplosion', 'creationExplosionInfo'),
        @('Multiplayer.ExplosionBatcher', 'CombineInto', 'destination', 'source'),
        @('Multiplayer.ExplosionBatcher', 'CanCombine', 'a', 'b'),
        @('Multiplayer.FlightSceneNetworkScript', 'CreateExplosionLocal', 'info'),
        @('Craft.BodyScript', 'HandleExplosiveBlast', 'parts')
    )) {
        $type = $game.GetType("Assets.Scripts.$($hook[0])")
        $methods = @($type.Methods | Where-Object Name -eq $hook[1])
        if ($methods.Count -ne 1) { throw "Missing or ambiguous hook $($hook[1])" }
        foreach ($parameter in $hook[2..($hook.Count - 1)]) {
            if ($parameter -notin $methods[0].Parameters.Name) { throw "Missing $parameter on $($hook[1])" }
        }
    }
    Write-Host 'PASS: all six event callbacks matched the installed Game.dll.'
    # These two calls must remain separate. The receiving RPC must exclude its sender after deserialization.
    $network = $game.GetType('Assets.Scripts.Multiplayer.FlightSceneNetworkScript')
    $post = $network.Methods | Where-Object Name -eq 'OnPostTick'
    $postCalls = ($post.Body.Instructions | ForEach-Object { $_.Operand.Name }) -join ' '
    if ($postCalls -notmatch 'GetNextExplosions .*ClientId CreateExplosionServer .*CreateExplosionLocal') {
        throw 'The stock batch send and local replay order has changed.'
    }
    $relay = $network.Methods | Where-Object Name -like 'RpcLogic___CreateExplosionRelay___*'
    $owner = @($relay.Body.Instructions | Where-Object { $_.Operand.Name -eq 'ClientId' })
    if ($owner.Count -ne 1 -or $owner[0].Next.OpCode.Name -notlike 'beq*' -or
        $owner[0].Next.Operand.OpCode.Name -ne 'ret') {
        throw 'The stock RPC sender exclusion has changed.'
    }
    Write-Host 'PASS: native batch send, local replay order and RPC sender exclusion.'
} finally { $game.Dispose() }
