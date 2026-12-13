param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$core = Join-Path $GameDir 'BepInEx/core'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$out = Join-Path $PSScriptRoot 'bin/chart-preferences'
$null = New-Item -ItemType Directory -Path $out -Force
$exe = Join-Path $out 'ChartPreferencesTests.exe'
$sources = @(
    (Join-Path $repo 'src/Engagement/EngagementPreferences.cs')
    (Join-Path $repo 'src/Map/TacticalChart.Engagement.cs')
    (Join-Path $repo 'src/Map/ChartUiScale.cs')
    (Join-Path $PSScriptRoot 'ChartPreferencesTests.cs')
)
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 "/reference:$framework/netstandard.dll" "/reference:$managed/UnityEngine.CoreModule.dll" "/reference:$managed/UnityEngine.TextRenderingModule.dll" "/reference:$core/BepInEx.dll" "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Chart preference tests did not compile.' }
$runtime = Join-Path $out 'ChartPreferencesTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe $core $managed
if ($LASTEXITCODE -ne 0) { throw 'Chart preference tests failed.' }
