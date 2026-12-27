param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'src/Engagement'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$unity = Join-Path $GameDir 'SimplePlanes 2_Data/Managed/UnityEngine.CoreModule.dll'
$out = Join-Path $PSScriptRoot 'bin/scene-session'
$null = New-Item -ItemType Directory -Path $out -Force
$exe = Join-Path $out 'SceneSessionTests.exe'
$inputs = @(
    "$source/AutoEngagementHost.cs"
    "$source/EngagementSettings.cs"
    "$source/../Map/ChartStanding.cs"
    "$source/EngagementPreferences.cs"
    "$source/TargetLifecycle.cs"
    "$source/TargetIdentity.cs"
    "$source/EngagementController.cs"
    "$source/WeaponChannel.cs"
    "$source/EngagementTypes.cs"
    "$PSScriptRoot/MultiplayerStateDoubles.cs"
    "$PSScriptRoot/SceneSessionDoubles.cs"
    "$PSScriptRoot/SceneSessionTests.cs"
)
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 /nowarn:0436,0649,0067 "/reference:$framework/netstandard.dll" "/reference:$unity" "/out:$exe" @inputs
if ($LASTEXITCODE) { throw 'Scene session tests failed to compile.' }
Copy-Item -LiteralPath $unity -Destination $out -Force
$runtime = Join-Path $out 'SceneSessionTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe
if ($LASTEXITCODE) { throw 'Scene session tests failed.' }
