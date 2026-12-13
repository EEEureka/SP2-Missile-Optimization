param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin/chart-clock')
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$unity = Join-Path $managed 'UnityEngine.CoreModule.dll'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$exe = Join-Path $OutputDirectory 'ChartClockTests.exe'
$sources = @((Join-Path $repo 'src/Map/TacticalChart.Clock.cs'), (Join-Path $PSScriptRoot 'ChartClockTests.cs'))
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 /nowarn:0436 "/reference:$framework/netstandard.dll" "/reference:$unity" "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Clock tests did not compile.' }
Copy-Item -LiteralPath $unity -Destination $OutputDirectory -Force
$runtime = Join-Path $OutputDirectory 'ChartClockTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe
if ($LASTEXITCODE -ne 0) { throw 'Clock tests failed.' }

# Check the installed setters and the stock menu keys mirrored by the clock.
Add-Type -LiteralPath (Join-Path $GameDir 'BepInEx/core/Mono.Cecil.dll')
$game = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'Game.dll'))
try {
    $pause = $game.MainModule.GetType('Assets.Scripts.Flight.PauseManager')
    foreach ($method in 'SetSlowMotion', 'SetFastForward') {
        $setter = $pause.Methods | Where-Object Name -eq $method
        $calls = $setter.Body.Instructions.Operand | Where-Object { $_ -is [Mono.Cecil.MethodReference] }
        foreach ($name in 'set_SlowMotionEnabled', 'set_FastForwardEnabled', 'ApplyCurrentTimescale') {
            if ($calls.Name -notcontains $name) { throw "Review speed selection in PauseManager.$method" }
        }
        if ($calls.Name -contains 'set_Paused') { throw "Review pause handling in PauseManager.$method" }
    }
    $menu = $game.MainModule.GetType('Assets.Scripts.Flight.UI.Panels.MenuPanelScript')
    $refresh = $menu.Methods | Where-Object Name -eq 'UpdateTimeButtons'
    foreach ($key in 'time-slow-button', 'time-normal-button', 'time-fast-button', 'btn-primary') {
        if ($refresh.Body.Instructions.Operand -notcontains $key) { throw "Stock time menu changed for $key" }
    }
    Write-Host 'Installed time-control contracts passed.'
}
finally { $game.Dispose() }
