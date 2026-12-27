param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [Parameter(Mandatory)][string]$UnityPath,
    [Parameter(Mandatory)][string]$PluginPath
)
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'bin\native-chart'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$source = Join-Path $PSScriptRoot 'NativeChartProbe.cs'
$loader = Join-Path $out 'ChartProbeLoader.dll'
$fixture = Join-Path $out 'NativeChartProbe.dll'
$plugin = (Resolve-Path -LiteralPath $PluginPath).Path
$managed = (Resolve-Path -LiteralPath "$GameDir\SimplePlanes 2_Data\Managed").Path
$core = (Resolve-Path -LiteralPath "$GameDir\BepInEx\core").Path
$refs = 'mscorlib','netstandard','System','System.Core','System.Runtime','Game','UnityEngine',
    'UnityEngine.CoreModule','Jundroo.Common','Jundroo.Packages','FishNet.Runtime' |
    ForEach-Object { "/reference:$managed\$_.dll" }
& $Csc /nologo /target:library /optimize+ /nostdlib+ /langversion:7.3 @refs "/reference:$core\0Harmony.dll" "/out:$fixture" $source
if ($LASTEXITCODE) { throw 'Native chart fixture compilation failed.' }

# Import only the small loader. Game and plugin files stay outside Unity's project.
& $Csc /nologo /target:library /optimize+ /langversion:7.3 /define:CHART_LOADER "/out:$loader" $source
if ($LASTEXITCODE) { throw 'Native chart loader compilation failed.' }
$argsForProbe = @('-chartAssemblies',('"' + (($managed,$core,$plugin,$fixture) -join '|') + '"'))
& "$PSScriptRoot\run-editor-probe.ps1" -UnityPath $UnityPath -Library $loader -Log "$out\chart.log" `
    -Method 'ChartProbeLoader.Run' -PassMarker 'NATIVE_CHART_PASS' -ExtraArguments $argsForProbe
