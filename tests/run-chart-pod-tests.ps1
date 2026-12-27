param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin/chart-pod')
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$unity = Join-Path $managed 'UnityEngine.CoreModule.dll'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$exe = Join-Path $OutputDirectory 'ChartPodTests.exe'
$sources = @((Join-Path $repo 'src/Map/TacticalChart.Pods.cs'), (Join-Path $PSScriptRoot 'ChartPodTests.cs'))
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 /nowarn:0436 "/reference:$framework/netstandard.dll" "/reference:$unity" "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Pod tests did not compile.' }
Copy-Item -LiteralPath $unity -Destination $OutputDirectory -Force
$runtime = Join-Path $OutputDirectory 'ChartPodTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe
if ($LASTEXITCODE -ne 0) { throw 'Pod tests failed.' }

# Keep the preview layer mask and range aligned with the installed targeting pod.
Add-Type -LiteralPath (Join-Path $GameDir 'BepInEx/core/Mono.Cecil.dll')
$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'Game.dll'))
try {
    $pod = $game.MainModule.GetType('Assets.Scripts.Craft.Parts.Modifiers.TargetingPodScript')
    $update = $pod.Methods | Where-Object Name -eq 'UpdateLaserTarget'
    $ops = $update.Body.Instructions.Operand
    if ($ops -notcontains 76558336) { throw 'Review the laser layer mask.' }
    $calls = $ops | Where-Object { $_ -is [Mono.Cecil.MethodReference] }
    foreach ($name in 'get_MaxDistance', 'GetTerrainOrSeaIntersection', 'SetLaserTargetPosition') {
        if ($calls.Name -notcontains $name) { throw "Review TargetingPodScript.UpdateLaserTarget for $name" }
    }
    Write-Host 'Installed laser targeting contracts passed.'
}
finally { $game.Dispose() }
