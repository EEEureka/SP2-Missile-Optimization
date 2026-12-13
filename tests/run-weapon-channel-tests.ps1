param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$unity = Join-Path $managed 'UnityEngine.CoreModule.dll'
$out = Join-Path $PSScriptRoot 'bin/weapon-channel'
$null = New-Item -ItemType Directory -Path $out -Force
$exe = Join-Path $out 'WeaponChannelTests.exe'
$sources = @(
    (Join-Path $repo 'src/Engagement/EngagementTypes.cs'),
    (Join-Path $repo 'src/Engagement/WeaponChannel.cs'),
    (Join-Path $PSScriptRoot 'WeaponChannelTests.cs')
)
# Pure logic layer: only the real UnityEngine.CoreModule is needed for EngagementTypes (Vector3).
# Game.dll is deliberately absent. The SDK csc has no implicit framework references, so mscorlib
# is given explicitly and netstandard is layered on top.
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 "/reference:$framework/mscorlib.dll" "/reference:$framework/netstandard.dll" "/reference:$unity" "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Weapon channel tests did not compile.' }
Copy-Item -LiteralPath $unity -Destination $out -Force
$runtime = Join-Path $out 'WeaponChannelTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe
if ($LASTEXITCODE -ne 0) { throw 'Weapon channel tests failed.' }
