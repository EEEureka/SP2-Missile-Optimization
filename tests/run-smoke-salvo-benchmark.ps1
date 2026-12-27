param(
    [Parameter(Mandatory)][string]$UnityPath,
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [Parameter(Mandatory)][string]$Craft,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet(1,2,8,40,64)][int]$Count=64,
    [ValidateSet('High','Balanced','Performance')][string]$Quality='High',
    [ValidateSet('Original','Contrail')][string]$Material='Original',
    [switch]$LongBurn
)
$ErrorActionPreference='Stop'
$root = Split-Path $PSScriptRoot -Parent
[xml]$xml=Get-Content -Raw -LiteralPath $Craft
$parts=$xml.SelectNodes("//Part[Missile.State[@name='HHQ9C']]")
if ($parts.Count -ne 64) { throw 'Expected 64 HHQ9C emitters in the craft.' }
foreach($p in $parts) {
    $m=$p.'Missile.State'
    $body=$p.'ProceduralMissile.State'
    $d=.16*[double]$body.radius*[double]$body.size
    if([Math]::Abs($d-.27) -gt .0001 -or [double]$m.maxForwardThrustForce -ne 90427.82 -or
        [double]$m.smokeOpacity -ne .999999 -or ($m.smokeScale -and [float]$m.smokeScale -ne 1)) {
        throw 'HHQ9C visual profile changed. Check the benchmark fixture.'
    }
}
$stage=(New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$parts | Select-Object -First $Count | ForEach-Object { $_.position } | Set-Content -Encoding ASCII -LiteralPath "$stage\emitters.csv"
$previous=$env:SP2_SMOKE_MOTION_OUT
$long=$env:SP2_SALVO_LONG
$previousQuality=$env:SP2_SALVO_QUALITY
$previousMaterial=$env:SP2_SALVO_MATERIAL
$env:SP2_SALVO_MATERIAL=$Material
$env:SP2_SALVO_QUALITY=$Quality
$env:SP2_SALVO_LONG=[int]$LongBurn.IsPresent
$env:SP2_SMOKE_MOTION_OUT=$stage
Push-Location $root
try {
& .\build-shader.ps1 -VerifyOnly
$managed=Join-Path $GameDir 'SimplePlanes 2_Data\Managed'
$refs=@('mscorlib','netstandard','System','System.Core','System.Runtime','Unity.Mathematics','Unity.Collections','Unity.RenderPipelines.Universal.Runtime','Unity.RenderPipelines.Core.Runtime','UnityEngine.CoreModule','UnityEngine.AssetBundleModule','UnityEngine.ImageConversionModule','UnityEngine.PhysicsModule','UnityEngine')|ForEach-Object{"/reference:$managed\$_.dll"}
$compiled="$stage\SceneSmokeCheck.dll"
& $Csc /nologo /target:library /optimize+ /langversion:7.3 /nostdlib+ "/out:$compiled" @refs `
    /resource:assets/sp2-smoke-windows.bundle,SP2MissileSmoke.Volume.bundle /resource:assets/IceClouds.png,SP2MissileSmoke.IceClouds.png `
    shader-project/Assets/TrailVolumeGpu.cs src/Smoke/SmokeAtlas.cs src/Smoke/VolumeSmoke.cs src/Smoke/VolumeTiles.cs `
    src/Smoke/VolumePath.cs src/Smoke/SmokeDepthOrder.cs src/Smoke/SmokeLayerQuality.cs src/Smoke/SmokeTrailHistory.cs `
    src/Smoke/MissileSmokePreset.cs src/Smoke/SmokeExhaustHeat.cs src/Smoke/NozzleLightField.cs tests/SmokeSalvoBenchmark.cs
if ($LASTEXITCODE) {throw 'Check build failed'}
$proj=(Resolve-Path shader-project).Path
$dir="$proj\Assets\Generated\Editor"
New-Item -ItemType Directory -Force -Path $dir|Out-Null
$dest="$dir\SceneSmokeCheck.dll"
if(Test-Path $dest){throw 'Unexpected existing test'}
Copy-Item -LiteralPath $compiled -Destination $dest
try{
$log="$stage\scene.log"
$editor=Start-Process -FilePath $UnityPath -ArgumentList @('-batchmode','-force-d3d11','-quit','-projectPath',('"'+$proj+'"'),'-executeMethod','SP2MissileSmoke.SmokeFrameTest.Run','-logFile',('"'+$log+'"')) -WindowStyle Hidden -PassThru
$editor.WaitForExit()
"Exit $($editor.ExitCode)"
Select-String -LiteralPath $log -Pattern 'exception:|SMOKE_FRAME|error |could not|cannot be loaded|reference has|does not exist|failed to load|should be called|assembly .+ not found'|Select-Object -Last 10|ForEach-Object {$_.Line.Substring(0,[Math]::Min($_.Line.Length,210))}
if ($editor.ExitCode -ne 0 -or !(Select-String -Path $log -SimpleMatch "SMOKE_FRAME_PASS salvo$Count" -Quiet)) {
    throw "Salvo benchmark failed. See $log"
}
Get-Content "$stage\salvo$Count.csv" | Select-String 'median'
}finally{
if((Get-FileHash -LiteralPath $compiled).Hash -eq (Get-FileHash -LiteralPath $dest).Hash){ Remove-Item -LiteralPath $dest }
}
} finally {
    Pop-Location
    $env:SP2_SMOKE_MOTION_OUT=$previous
    $env:SP2_SALVO_LONG=$long
    $env:SP2_SALVO_QUALITY=$previousQuality
    $env:SP2_SALVO_MATERIAL=$previousMaterial
}
