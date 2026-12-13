param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$core = Join-Path $GameDir 'BepInEx/core'
$out = Join-Path $PSScriptRoot 'bin/splash'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe = Join-Path $out 'SplashReplayTests.exe'
$netstandard = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/netstandard.dll'
$unity = Join-Path $managed 'UnityEngine.CoreModule.dll'
$particles = Join-Path $managed 'UnityEngine.ParticleSystemModule.dll'
$harmony = Join-Path $core '0Harmony.dll'
$sources = @('src/Water/SplashProfile.cs','src/Water/SplashWaterSamples.cs','src/Water/SplashQueue.cs',
    'src/Water/SplashDroplets.cs','src/Water/SplashBillboards.cs','src/Water/SplashLayers.cs','tests/SplashReplayTests.cs') |
    ForEach-Object { Join-Path $project $_ }
& $Csc /nologo /optimize+ /langversion:7.3 /target:exe "/out:$exe" "/reference:$netstandard" "/reference:$unity" "/reference:$particles" "/reference:$harmony" @sources
if ($LASTEXITCODE -ne 0) { throw 'Splash replay compilation failed.' }
Copy-Item -LiteralPath $unity,$particles,$harmony -Destination $out -Force
$runtime = Join-Path $out 'SplashReplayTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' |
    Set-Content -LiteralPath $runtime -Encoding Ascii
& dotnet exec --runtimeconfig $runtime $exe
if ($LASTEXITCODE -ne 0) { throw 'Splash replay failed.' }

$hostExe = Join-Path $out 'SplashHostReplay.exe'
$hostSources = @('src/Water/SplashProfile.cs','src/Water/SplashWaterSamples.cs','src/Water/SplashQueue.cs',
    'src/Water/MissileSplashHost.cs','tests/SplashHostReplay.cs') | ForEach-Object { Join-Path $project $_ }
& $Csc /nologo /optimize+ /langversion:7.3 /target:exe /nowarn:0436,0649 "/out:$hostExe" "/reference:$netstandard" "/reference:$unity" "/reference:$harmony" @hostSources
if ($LASTEXITCODE -ne 0) { throw 'Remote splash host replay compilation failed.' }
& dotnet exec --runtimeconfig $runtime $hostExe
if ($LASTEXITCODE -ne 0) { throw 'Remote splash host replay failed.' }

# The visual tap reads only the root-body section of an already accepted native packet.
Add-Type -LiteralPath (Join-Path $core 'Mono.Cecil.dll')
$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'Game.dll'))
try {
    $serializer = $game.MainModule.GetType('Assets.Scripts.Multiplayer.CraftStateSerializer')
    $method = $serializer.Methods | Where-Object Name -eq 'SerializeRead'
    $calls = @($method.Body.Instructions | ForEach-Object Operand |
        Where-Object { $_ -is [Mono.Cecil.MethodReference] -and $_.Name -match '^(Read|GetBody$)' } |
        ForEach-Object Name)
    $expected = 'ReadInt32 ReadSingle ReadVector3 ReadUInt8Unpacked ReadInt32 ReadVector3 ReadQuaternion32 ReadVector3 ReadVector3 GetBody'
    if (($calls[0..9] -join ' ') -ne $expected -or '_lastPhysicsTime' -notin $serializer.Fields.Name) {
        throw 'The installed body snapshot layout changed.'
    }
    Write-Host 'PASS installed game snapshot reader order and source-time field.'
    $config = $game.MainModule.GetType('Assets.Scripts.Multiplayer.BodyConfigurationState')
    $hide = @($config.Methods | Where-Object Name -eq 'UpdateAircraftFromMessage')
    if ($hide.Count -ne 1 -or ($hide[0].Parameters.Name -join ' ') -ne 'netAircraft message' -or
        'get_DeadBodies' -notin $hide[0].Body.Instructions.Operand.Name -or 'SetActive' -notin $hide[0].Body.Instructions.Operand.Name) {
        throw 'The installed remote display removal hook changed.'
    }
    Write-Host 'PASS installed game remote display removal hook.'
} finally { $game.Dispose() }
