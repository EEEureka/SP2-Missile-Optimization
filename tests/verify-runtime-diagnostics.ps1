param([Parameter(Mandatory)][string]$GameDir,
    [string]$PluginPath = (Join-Path $PSScriptRoot '../bin/SP2MissileOptimization.dll'))
$ErrorActionPreference = 'Stop'
Add-Type -LiteralPath "$GameDir/BepInEx/core/Mono.Cecil.dll"
$module = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $PluginPath).Path)
try {
    $unexpected = @()
    foreach ($member in $module.GetMemberReferences()) {
        $type = $member.DeclaringType.FullName
        if ($type -match '^(BepInEx\.Logging\.|Unity\.Profiling\.|UnityEngine\.Profiling\.|System\.Diagnostics\.(Stopwatch|Trace|Debug)$)' -or
            ($type -eq 'BepInEx.BaseUnityPlugin' -and $member.Name -eq 'get_Logger') -or
            ($type -eq 'UnityEngine.Debug' -and $member.Name -match '^(Log|Assert)') -or
            ($type -eq 'System.Console' -and $member.Name -match '^Write') -or
            ($type -eq 'System.IO.File' -and $member.Name -match '^(Append|Write|Create)')) {
            $unexpected += $member.FullName
        }
    }
    foreach ($type in $module.GetTypes()) {
        if ($type.Name -in 'LocalAiEventTrace','EngagementLog','RoomLoop','RoomHooks','RenderTiming') {
            $unexpected += $type.FullName
        }
        foreach ($method in $type.Methods) {
            if ($method.Name -in 'ReportIntake','ReportActivity','get_LastFrameWaterQueries') { $unexpected += $method.FullName }
            if (!$method.HasBody) { continue }
            foreach ($op in $method.Body.Instructions) {
                if ($op.OpCode.Name -eq 'ldstr' -and $op.Operand -match '^(Log$|\[Engagement\]|\[LocalAI\]|\[Splash\]|frames\.csv$|gpu\.csv$)') {
                    $unexpected += $method.FullName
                }
            }
        }
    }
    if ($unexpected.Count) {throw "Runtime logging or diagnostic hooks found in $($module.Name): $($unexpected -join ', ')"}
    Write-Host "PASS runtime log and profiler reference check ($($module.Mvid))"
} finally { $module.Dispose() }
