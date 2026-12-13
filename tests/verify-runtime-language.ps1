param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$PluginPath = (Join-Path $PSScriptRoot '../bin/SP2MissileOptimization.dll')
)
$ErrorActionPreference = 'Stop'
Add-Type -LiteralPath "$GameDir/BepInEx/core/Mono.Cecil.dll"
$module = [Mono.Cecil.ModuleDefinition]::ReadModule((Resolve-Path -LiteralPath $PluginPath).Path)
try {
    # The menu tests use a settings double. Check the actual settings and key binding in the DLL.
    $required = @{
        'SP2MissileOptimization.UpdateSettings' = @('Plugin Updates', 'Plugin Update Notices')
        'SP2MissileOptimization.Map.ChartInsetBinding' = @('Toggle Picture-in-Picture')
    }
    $bilingual = @('SP2MissileOptimization.Map.TacticalChart', 'SP2MissileOptimization.Map.ChartTrack',
        'SP2MissileOptimization.Map.MapContact')
    foreach ($type in $module.GetTypes()) {
        if ($type.FullName -in $bilingual) { continue }
        foreach ($method in $type.Methods) {
            if (!$method.HasBody) { continue }
            foreach ($op in $method.Body.Instructions) {
                if ($op.OpCode.Name -eq 'ldstr') {
                    if ($op.Operand -match '[\u3400-\u9fff\uf900-\ufaff]') {
                        throw "Chinese text outside the bilingual chart in $($method.FullName)"
                    }
                    if ($required.ContainsKey($type.FullName)) {
                        $required[$type.FullName] = @($required[$type.FullName] -cne $op.Operand)
                    }
                } elseif ($op.Operand -is [Mono.Cecil.MethodReference] -and
                          $op.Operand.FullName -eq 'UnityEngine.SystemLanguage UnityEngine.Application::get_systemLanguage()') {
                    throw "Unexpected device language lookup in $($method.FullName)"
                }
            }
        }
    }
    foreach ($entry in $required.GetEnumerator()) {
        if ($entry.Value.Count) { throw "Missing English text in $($entry.Key) ($($entry.Value -join ', '))" }
    }
    Write-Host 'PASS English settings and shortcut, no Chinese UI strings or system language lookups outside the bilingual chart'
} finally { $module.Dispose() }
