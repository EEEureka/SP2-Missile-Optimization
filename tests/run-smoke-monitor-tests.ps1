param(
    [Parameter(Mandatory)][string]$Csc,
    [string]$GameDir
)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$output = Join-Path $project 'bin/monitor-check'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$test = Join-Path $output 'SmokeMonitorTests.exe'
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 /define:SP2_SMOKE_MONITOR "/out:$test" `
    "$project/src/Smoke/SmokeMonitor.cs" "$project/src/Smoke/SmokeLayerQuality.cs" "$PSScriptRoot/SmokeMonitorTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Smoke monitor test compilation failed.' }
& $test (Join-Path $output ([guid]::NewGuid().ToString('N')))
if ($LASTEXITCODE -ne 0) { throw 'Smoke monitor tests failed.' }

if ($GameDir) {
    $build = @{ GameDir = $GameDir; Csc = $Csc; OutputDirectory = $output; CodeOnly = $true }
    & "$project/build.ps1" @build
    & "$project/build.ps1" @build -SmokeMonitor
    $normal = "$output/codecheck/SP2MissileOptimization.dll"
    $monitor = "$output/monitor/codecheck/SP2MissileOptimization.dll"
    & "$PSScriptRoot/verify-runtime-diagnostics.ps1" -GameDir $GameDir -PluginPath $normal
    foreach ($file in $normal, $monitor) {
        $module = [Mono.Cecil.ModuleDefinition]::ReadModule($file)
        try {
            $hasMonitor = $null -ne $module.GetType('SP2MissileSmoke.SmokeMonitor')
            if ($hasMonitor -ne ($file -eq $monitor)) { throw "Unexpected monitor state in $file" }
        } finally { $module.Dispose() }
    }
    Write-Host 'PASS local smoke monitor build isolation'
}
