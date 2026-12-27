param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [Parameter(Mandatory)][string]$UnityPath,
    [string]$PluginPath = (Join-Path $PSScriptRoot '..\bin\SP2MissileOptimization.dll')
)
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'bin\trail-dropdown'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$source = Join-Path $PSScriptRoot 'NativeTrailDropdownProbe.cs'
$loader = Join-Path $out 'TrailDropdownLoader.dll'
$fixture = Join-Path $out 'NativeTrailDropdownProbe.dll'
$plugin = (Resolve-Path -LiteralPath $PluginPath).Path
$managed = (Resolve-Path -LiteralPath "$GameDir\SimplePlanes 2_Data\Managed").Path
$core = (Resolve-Path -LiteralPath "$GameDir\BepInEx\core").Path
$refs = 'mscorlib','netstandard','System','System.Core','System.Runtime','System.Xml','System.Xml.Linq',
    'Game','Jundroo.Common','Jundroo.Packages','UnityEngine','UnityEngine.CoreModule','UnityEngine.AudioModule',
    'UnityEngine.UIModule','UnityEngine.UI','Unity.TextMeshPro' |
    ForEach-Object { "/reference:$managed\$_.dll" }
& $Csc /nologo /target:library /optimize+ /nostdlib+ /langversion:7.3 @refs "/reference:$core\0Harmony.dll" `
    "/reference:$core\BepInEx.dll" "/out:$fixture" $source
if ($LASTEXITCODE) { throw 'Native trail dropdown fixture compilation failed.' }

# Only the loader is imported into the editor. The fixture, game libraries and test config stay outside Assets.
& $Csc /nologo /target:library /optimize+ /langversion:7.3 /define:TRAIL_DROPDOWN_LOADER "/out:$loader" $source
if ($LASTEXITCODE) { throw 'Native trail dropdown loader compilation failed.' }
$probeArguments = @('-trailAssemblies',('"' + (($managed,$core,$plugin,$fixture) -join '|') + '"'))
& "$PSScriptRoot\run-editor-probe.ps1" -UnityPath $UnityPath -Library $loader -Log "$out\dropdown.log" `
    -Method 'TrailDropdownLoader.Run' -PassMarker 'NATIVE_DROPDOWN_PASS' -ExtraArguments $probeArguments
Select-String -LiteralPath "$out\dropdown.log" -Pattern '^NATIVE_DROPDOWN' | Select-Object -ExpandProperty Line
