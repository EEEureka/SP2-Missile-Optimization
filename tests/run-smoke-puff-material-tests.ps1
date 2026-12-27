param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [string]$UnityPath
)
$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'SimplePlanes 2_Data\Managed'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Smoke'
$out = Join-Path $PSScriptRoot 'bin\smoke-puff-material'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe = Join-Path $out 'SmokePuffMaterialTests.exe'
$files = 'SmokeAtlas', 'SmokeTrailHistory', 'SmokeLoop', 'SmokeGradient', 'SmokePuffLayout', 'SmokePuffBudget',
    'SmokeDepthOrder', 'SmokeFrustum', 'MissileSmokePreset', 'SmokeExhaustHeat', 'SmokeLayerQuality', 'SmokeSceneLight',
    'NozzleLightField' | ForEach-Object { Join-Path $source "$_.cs" }
$files += (Get-ChildItem -LiteralPath $source -Filter 'SmokePuffMesh*.cs' -File).FullName
$references = 'mscorlib', 'netstandard', 'System', 'System.Core', 'System.Runtime', 'Unity.Mathematics',
    'UnityEngine.CoreModule', 'UnityEngine.AssetBundleModule', 'UnityEngine.ImageConversionModule', 'Unity.Collections', 'Game' |
    ForEach-Object { "/reference:$managed\$_.dll" }
& $Csc /nologo /target:exe /optimize+ /nostdlib+ /langversion:7.3 "/out:$exe" @references @files (Join-Path $PSScriptRoot 'SmokePuffMaterialTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Smoke puff material test compilation failed.' }
Copy-Item -LiteralPath "$managed\Unity.Mathematics.dll", "$managed\UnityEngine.CoreModule.dll", "$managed\UnityEngine.AssetBundleModule.dll" -Destination $out -Force
$runtime = Join-Path $out 'SmokePuffMaterialTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe
if ($LASTEXITCODE -ne 0) { throw 'Smoke puff material tests failed.' }
if (!$UnityPath) { return }

# Unity uses the actual URP particle shader and both production draw paths.
$root = Split-Path $PSScriptRoot -Parent
$assembly = Join-Path $out 'PuffRenderProbe.dll'
$references = 'mscorlib', 'netstandard', 'System', 'System.Core', 'System.Runtime', 'Unity.Mathematics',
    'UnityEngine.CoreModule', 'UnityEngine.AssetBundleModule', 'UnityEngine.ImageConversionModule', 'UnityEngine.ParticleSystemModule',
    'Unity.Collections', 'Unity.RenderPipelines.Universal.Runtime', 'Unity.RenderPipelines.Core.Runtime' |
    ForEach-Object { "/reference:$managed\$_.dll" }
& $Csc /nologo /target:library /optimize+ /nostdlib+ /langversion:7.3 "/out:$assembly" @references @files `
    "$source\MissileSmokeMesh.cs" "$PSScriptRoot\SmokePuffMaterialTests.cs" "$PSScriptRoot\SmokePuffRenderProbe.cs" `
    "/resource:$root\assets\sp2-trail-loops.png,SP2MissileSmoke.TrailLoops.png" `
    "/resource:$root\assets\sp2-smoke-windows.bundle,SP2MissileSmoke.Volume.bundle" `
    "/resource:$root\assets\IceClouds.png,SP2MissileSmoke.IceClouds.png"
if ($LASTEXITCODE) { throw 'Puff render probe compilation failed.' }
& "$PSScriptRoot\run-editor-probe.ps1" -UnityPath $UnityPath -Library $assembly -Log "$out\puff-render.log" `
    -Method 'SP2MissileSmoke.SmokePuffMesh.RenderProbe' -PassMarker 'PUFF_RENDER_PASS' `
    -ExtraArguments @('-smokeOutput',('"' + $out + '"'))
