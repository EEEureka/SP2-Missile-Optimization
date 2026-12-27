param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$PluginPath = (Join-Path $PSScriptRoot '../bin/SP2MissileOptimization.dll')
)
$ErrorActionPreference = 'Stop'
# Exercise the compiled settings category with a temporary BepInEx configuration.
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$core = Join-Path $GameDir 'BepInEx/core'
foreach ($file in "$core/BepInEx.dll", "$managed/UnityEngine.CoreModule.dll", "$managed/Jundroo.Common.dll") {
    [void][Reflection.Assembly]::LoadFrom($file)
}
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $PluginPath).Path)
$visuals = $assembly.GetType('SP2MissileSmoke.MissileVisualSettings', $true)
$flags = [Reflection.BindingFlags]'Static, NonPublic'
$bind = $visuals.GetMethod('BindConfig', $flags)
$instance = $visuals.GetProperty('Instance', $flags)
$preferBeta = $visuals.GetProperty('PreferBetaSmoke', $flags)
$betaQuality = $visuals.GetProperty('BetaQuality', $flags)
$contrail = $visuals.GetProperty('UseContrailMaterial', $flags)
$trailName = $visuals.GetMethod('TrailName', $flags)
$modes = @('Legacy', 'Volume', 'Contrail')
$trailLabels = @('Layered Puffs', 'Volumetric Smoke', 'Soft Contrail')
$stream = $assembly.GetManifestResourceStream('SP2MissileSmoke.IceClouds.png')
if (!$stream) { throw 'Missing contrail flipbook.' }
try {
    if ((Get-FileHash -InputStream $stream).Hash -cne '55A0C21EE15A83B913B61C450B81F8754AE000F39F146BE901C44C41C547D361') {
        throw 'The embedded texture differs from the SP2 Turbofan Contrails IceClouds atlas.'
    }
} finally { $stream.Dispose() }
$levels = @('Performance', 'Balanced', 'High')

function Assert-ActiveSmoke([string]$mode, [int]$qualityIndex, [string]$phase) {
    if ($preferBeta.GetValue($null) -ne ($mode -ceq 'Volume') -or
        $contrail.GetValue($null) -ne ($mode -ceq 'Contrail') -or
        $betaQuality.GetValue($null).ToString() -cne $levels[$qualityIndex]) {
        throw "Expected $mode and $($levels[$qualityIndex]) $phase."
    }
}

$path = [IO.Path]::GetTempFileName()
try {
    Assert-ActiveSmoke 'Volume' 2 'before binding'
    $base = "[MissileSmoke]`nUseMachDiamondFlame = false`nLifetimeSeconds = 17`nLodViewportPercent = 1.25`n"
    # A saved trail wins over old keys. Without it, the old IceClouds choice wins over the volume switch.
    foreach ($case in @(
        @('Volume', 2, ''),
        @('Contrail', 2, 'SmokeTrail = Contrail'),
        @('Contrail', 1, "SmokeTrail = Contrail`nPreferBetaSmoke = false`nSmokeMaterial = 0`nBetaSmokeQuality = 1"),
        @('Legacy', 2, "SmokeTrail = Legacy`nSmokeMaterial = 1"),
        @('Legacy', 2, 'PreferBetaSmoke = false'),
        @('Volume', 1, "PreferBetaSmoke = true`nSmokeMaterial = 0`nBetaSmokeQuality = 1"),
        @('Contrail', 2, "PreferBetaSmoke = true`nSmokeMaterial = 1"),
        @('Contrail', 0, "PreferBetaSmoke = false`nSmokeMaterial = 1`nBetaSmokeQuality = 0")
    )) {
        $expected, $expectedQuality, $oldConfig = $case
        [IO.File]::WriteAllText($path, $base + $oldConfig + "`n")
        # Each step starts with a fresh config and category, including the last read after Apply.
        foreach ($step in @(@('Legacy', 2), @('Volume', 2), @('Contrail', 2), @('Contrail', 1),
            @('Legacy', 1), @('Volume', 1), @('Volume', 0), @('Legacy', 0), @('Contrail', 0),
            @('Volume', 2), @('Read', 2))) {
            $nextMode, $nextQuality = $step
            $config = [BepInEx.Configuration.ConfigFile]::new($path, $false)
            $bind.Invoke($null, (,$config))
            $category = $instance.GetValue($null)
            $category.Initialize()
            $settings = @{}
            foreach ($row in $category.Settings) { $settings.Add($row.XmlName, $row) }
            $trail = $settings['smokeTrail']
            if ($trail -isnot [Jundroo.Common.Settings.IEnumSetting] -or $trail.XmlName -cne 'smokeTrail' -or
                ($trail.AvailableStringValues -join ',') -cne ($modes -join ',') -or
                $settings.ContainsKey('preferBetaSmoke') -or $settings.ContainsKey('smokeMaterial')) {
                throw 'Expected one smoke trail selector offering Legacy, Volume and Contrail in order.'
            }
            for ($i = 0; $i -lt $modes.Count; ++$i) {
                $value = $trail.AvailableValues[$i]
                if ($value.ToString() -cne $modes[$i] -or $trailName.Invoke($null, (,$value)) -cne $trailLabels[$i]) {
                    throw "Wrong dropdown label for $($modes[$i])."
                }
                if (!$trail.Description.Contains($trailLabels[$i])) { throw "Missing $($trailLabels[$i]) in the trail tooltip." }
            }
            $quality = $settings['betaSmokeQuality']
            if ($trail.DisplayName -cne 'Smoke Trail' -or $quality.DisplayName -cne 'Smoke Quality' -or
                !$quality.Description.Contains('Volumetric Smoke')) { throw 'Incorrect smoke setting names or quality tooltip.' }
            if (!$quality -or $quality.Min -ne 0 -or $quality.Max -ne 2 -or $quality.Step -ne 1 -or
                $quality.DisplayOrder -le $trail.DisplayOrder -or
                $quality.DisplayOrder -ge $settings['useMachDiamondFlame'].DisplayOrder) {
                throw 'Missing three-step quality slider after the trail selector.'
            }
            if ($trail.Value.ToString() -cne $expected -or $quality.Value -ne $expectedQuality -or
                $quality.DisplayValue -cne $levels[$expectedQuality]) {
                throw "Expected $expected and $($levels[$expectedQuality]) after opening settings. Seed config was [$oldConfig]."
            }
            Assert-ActiveSmoke $expected $expectedQuality 'after opening settings'
            if ($settings['useMachDiamondFlame'].Value -ne $false -or $settings['LifetimeSeconds'].Value -ne 17 -or
                $settings['LodViewportPercent'].Value -ne 1.25) { throw 'Changing trails altered existing preferences.' }
            if ($nextMode -eq 'Read') { break }

            $saved = [IO.File]::ReadAllText($path)
            $preview = $modes[([array]::IndexOf($modes, $expected) + 1) % 3]
            $trail.SetStringValue($preview)
            $quality.Value = ($expectedQuality + 1) % 3
            if ($trail.Value.ToString() -cne $preview) { throw "Could not select $preview." }
            Assert-ActiveSmoke $expected $expectedQuality 'before Apply'
            $category.RevertChanges()
            if ($trail.Value.ToString() -cne $expected -or $quality.Value -ne $expectedQuality -or
                [IO.File]::ReadAllText($path) -cne $saved) { throw 'Cancel changed the saved trail or quality.' }
            Assert-ActiveSmoke $expected $expectedQuality 'after Cancel'

            $trail.SetStringValue($nextMode)
            $quality.Value = $nextQuality
            $category.CommitChanges()
            Assert-ActiveSmoke $nextMode $nextQuality 'after Apply'
            if ($nextMode -cne $expected -or $nextQuality -ne $expectedQuality) {
                $applied = [IO.File]::ReadAllText($path)
                if ($applied -cnotmatch "(?m)^SmokeTrail\s*=\s*$nextMode\s*$" -or
                    $applied -cnotmatch "(?m)^BetaSmokeQuality\s*=\s*$nextQuality\s*$") {
                    throw "Apply did not save $nextMode and quality $nextQuality."
                }
            }
            $expected = $nextMode
            $expectedQuality = $nextQuality
        }
    }
    Write-Host 'PASS embedded IceClouds, renderer selection for all three trails, settings migration, quality, Cancel, Apply and persistence'
} finally {
    Remove-Item -LiteralPath $path -Force
}
