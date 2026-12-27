param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [string]$ReleaseVersion,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'),
    [string]$UnityPath,
    [switch]$CodeOnly,
    [switch]$SmokeMonitor
)

$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'SimplePlanes 2_Data\Managed'
$core = Join-Path $GameDir 'BepInEx\core'
$referenceNames = @(
    'mscorlib.dll', 'netstandard.dll', 'System.dll', 'System.Core.dll', 'System.Runtime.dll',
    'System.Xml.dll', 'System.Xml.Linq.dll', 'System.Net.Http.dll', 'Newtonsoft.Json.dll',
    'Game.dll', 'Jundroo.Common.dll', 'Jundroo.Packages.dll', 'FishNet.Runtime.dll', 'Rewired_Core.dll',
    'Unity.Collections.dll', 'Unity.Mathematics.dll', 'Unity.RenderPipelines.Universal.Runtime.dll',
    'Unity.RenderPipelines.Core.Runtime.dll'
)
$references = @($referenceNames | ForEach-Object { Join-Path $managed $_ })
$references += @(Get-ChildItem -LiteralPath $managed -Filter 'UnityEngine*.dll' -File | Select-Object -ExpandProperty FullName)
$references += (Join-Path $core 'BepInEx.dll'), (Join-Path $core '0Harmony.dll')
$atlas = Join-Path $PSScriptRoot 'assets\missile-smoke-puffs.png'
$trailLoops = Join-Path $PSScriptRoot 'assets\sp2-trail-loops.png'
$contrail = Join-Path $PSScriptRoot 'assets\IceClouds.png'
$splashAtlas = Join-Path $PSScriptRoot 'assets\splash-v2.png'
foreach ($file in @($Csc, $atlas, $trailLoops, $contrail, $splashAtlas) + $references) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file missing: $file" }
}

$bin = [IO.Path]::GetFullPath($OutputDirectory)
if ($SmokeMonitor) {
    if ($ReleaseVersion) { throw 'SmokeMonitor is for local development only. Omit ReleaseVersion.' }
    $bin = Join-Path $bin 'monitor'
    Write-Warning 'Local smoke monitor enabled. Do not distribute this DLL.'
}
if ($CodeOnly) {
    if ($ReleaseVersion -or $UnityPath) { throw 'CodeOnly checks cannot use ReleaseVersion or UnityPath.' }
    $bin = Join-Path $bin 'codecheck'
    Write-Warning 'CodeOnly checks omit the smoke bundle. Do not deploy this DLL.'
}
else {
    $shaderBuild = Join-Path $PSScriptRoot 'build-shader.ps1'
    if ($UnityPath) { & $shaderBuild -UnityPath $UnityPath }
    & $shaderBuild -VerifyOnly
    $smokeBundle = Join-Path $PSScriptRoot 'assets\sp2-smoke-windows.bundle'
}
New-Item -ItemType Directory -Path $bin -Force | Out-Null
if (-not $CodeOnly -and -not $SmokeMonitor -and -not $ReleaseVersion -and (Get-Command git -ErrorAction SilentlyContinue)) {
    $repo = git -C $PSScriptRoot rev-parse --show-toplevel 2>$null
    if ($LASTEXITCODE -eq 0 -and $repo -and [IO.Path]::GetFullPath($repo) -eq $PSScriptRoot) {
        $dirty = git -C $PSScriptRoot status --porcelain
        if ($LASTEXITCODE -eq 0 -and -not $dirty) {
            $tags = @(git -C $PSScriptRoot tag --points-at HEAD --list 'v[0-9]*')
            if ($LASTEXITCODE -eq 0 -and $tags.Count -eq 1) { $ReleaseVersion = $tags[0] }
        }
    }
}
$label = 'dev'
$coreVersion = 'Plugin.DevelopmentBaseVersion'
if ($ReleaseVersion) {
    $label = $ReleaseVersion -creplace '^v', ''
    $pattern = '\A((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z'
    $match = [regex]::Match($label, $pattern)
    if ($label.Length -gt 128 -or -not $match.Success -or
        ($match.Groups[2].Value.Split('.') -match '^0[0-9]+$') -or -not ($match.Groups[1].Value -as [version])) {
        throw "Invalid release version: $ReleaseVersion"
    }
    $coreVersion = '"' + $match.Groups[1].Value + '"'
}
$versionSource = Join-Path $bin 'BuildRelease.g.cs'
[IO.File]::WriteAllText($versionSource, "namespace SP2MissileOptimization { internal static class BuildRelease { internal const string Label = ""$label""; internal const string CoreVersion = $coreVersion; } }")
$output = Join-Path $bin 'SP2MissileOptimization.dll'
$arguments = @('/nologo', '/target:library', '/optimize+', '/deterministic+', '/langversion:7.3', '/nostdlib+',
    "/pathmap:$PSScriptRoot=.", "/out:$output", "/resource:$atlas,SP2MissileSmoke.Puffs.png",
    "/resource:$trailLoops,SP2MissileSmoke.TrailLoops.png",
    "/resource:$contrail,SP2MissileSmoke.IceClouds.png",
    "/resource:$splashAtlas,SP2MissileOptimization.Water.SplashV2.png")
if (-not $CodeOnly) { $arguments += "/resource:$smokeBundle,SP2MissileSmoke.Volume.bundle" }
if ($SmokeMonitor) { $arguments += '/define:SP2_SMOKE_MONITOR' }
$arguments += @($references | ForEach-Object { "/reference:$_" })
$arguments += (Join-Path $PSScriptRoot 'shader-project\Assets\TrailVolumeGpu.cs')
$arguments += (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File -Recurse | Sort-Object FullName).FullName
$arguments += $versionSource
& $Csc @arguments
if ($LASTEXITCODE -ne 0) { throw "Missile Optimization build failed: $LASTEXITCODE" }
Write-Host "Built: $output"
Write-Host "Release label: $label"
Write-Host "SHA256: $((Get-FileHash -LiteralPath $output).Hash)"
