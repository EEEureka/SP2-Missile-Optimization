param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [string]$NozzleTransitionCsv
)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data\Managed'
$smokeSource = Join-Path $project 'src\Smoke'
$mathDll = Join-Path $managed 'Unity.Mathematics.dll'
$outDir = Join-Path $PSScriptRoot 'bin\smoke'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$output = Join-Path $outDir 'MissileSmokeTests.exe'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$sources = @('SmokeTrailHistory.cs', 'SmokeLoop.cs', 'SmokeGradient.cs', 'SmokePuffLayout.cs', 'SmokePuffBudget.cs', 'SmokeDepthOrder.cs', 'SmokeFrustum.cs',
    'MissileSmokePreset.cs', 'SmokeHistoryBatch.cs', 'SmokeExhaustHeat.cs', 'MachDiamondProfile.cs', 'NozzleVisualTransition.cs', 'SmokeLayerQuality.cs') |
    ForEach-Object { Join-Path $smokeSource $_ }
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 "/out:$output" "/reference:$mathDll" "/reference:$framework\netstandard.dll" @sources (Join-Path $PSScriptRoot 'MissileSmokeTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Smoke test compilation failed.' }
Copy-Item -LiteralPath $mathDll -Destination $outDir -Force
Copy-Item -LiteralPath (Join-Path $managed 'UnityEngine.CoreModule.dll') -Destination $outDir -Force
$runtime = Join-Path $outDir 'MissileSmokeTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
$testArguments = @()
if ($NozzleTransitionCsv) {
    $testArguments += $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($NozzleTransitionCsv)
}
& dotnet exec --runtimeconfig $runtime $output @testArguments
if ($LASTEXITCODE -ne 0) { throw 'Smoke history tests failed.' }
