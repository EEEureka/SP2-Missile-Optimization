param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$out = Join-Path $PSScriptRoot 'bin/engagement-threat'
$null = New-Item -ItemType Directory -Path $out -Force
$exe = Join-Path $out 'EngagementThreatTests.exe'
$sources = @('EngagementTypes', 'ContactTrack', 'ThreatMath' | ForEach-Object { Join-Path $repo "src/Engagement/$_.cs" })
$sources += Join-Path $PSScriptRoot 'EngagementThreatTests.cs'

# Real net8.0 framework assemblies. The SDK's csc ships no csc.rsp, so the core library must be
# named explicitly. Game.dll is deliberately absent: the files under test must not reference any
# Assets.Scripts.*, HarmonyLib or BepInEx type, and this build is what proves it stays that way.
$dotnetRoot = Split-Path (Get-Command dotnet).Source -Parent
$frameworkDir = Get-ChildItem (Join-Path $dotnetRoot 'shared/Microsoft.NETCore.App') -Directory |
    Where-Object Name -Like '8.*' | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $frameworkDir) { throw 'No Microsoft.NETCore.App 8.x runtime is installed.' }
$framework = $frameworkDir.FullName
$core = @('System.Private.CoreLib', 'System.Runtime', 'System.Runtime.Extensions', 'System.Console', 'System.IO.FileSystem',
    'System.Reflection', 'System.Runtime.Loader', 'netstandard', 'mscorlib' |
    ForEach-Object { "/reference:$framework/$_.dll" })
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 @core "/reference:$managed/UnityEngine.CoreModule.dll" "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Engagement threat tests did not compile.' }
Copy-Item -LiteralPath (Join-Path $managed 'UnityEngine.CoreModule.dll') -Destination $out -Force
$runtime = Join-Path $out 'EngagementThreatTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe $managed
if ($LASTEXITCODE -ne 0) { throw 'Engagement threat tests failed.' }
