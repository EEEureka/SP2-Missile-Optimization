param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Map\MapFlightData.cs'
$trackSource = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Map\ChartTracks.cs'
$standingSource = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Map\ChartStanding.cs'
$managed = Join-Path $GameDir 'SimplePlanes 2_Data\Managed'
$coreModule = Join-Path $managed 'UnityEngine.CoreModule.dll'
$outDir = Join-Path $PSScriptRoot 'bin\map-data'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# Compile the production reader against the installed SP2 assemblies before exercising the event fixtures.
$realDll = Join-Path $outDir 'MapFlightDataApiCheck.dll'
$references = 'mscorlib','netstandard','System','System.Core','System.Runtime','Game','UnityEngine',
    'UnityEngine.CoreModule','Jundroo.Common','Jundroo.Packages','FishNet.Runtime' |
    ForEach-Object { '/reference:' + (Join-Path $managed "$_.dll") }
& $Csc /nologo /target:library /langversion:7.3 /nostdlib+ "/out:$realDll" @references $source $trackSource $standingSource
if ($LASTEXITCODE -ne 0) { throw 'Installed SP2 map API compilation failed.' }

$output = Join-Path $outDir 'MapFlightDataTests.exe'
$netstandard = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\netstandard.dll'
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 "/out:$output" "/reference:$netstandard" "/reference:$coreModule" $source $trackSource $standingSource (Join-Path $PSScriptRoot 'MapFlightDataDoubles.cs') (Join-Path $PSScriptRoot 'MapFlightDataTests.cs') (Join-Path $PSScriptRoot 'ChartTrackTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Map flight data test compilation failed.' }
Copy-Item -LiteralPath $coreModule -Destination $outDir -Force
$runtime = Join-Path $outDir 'MapFlightDataTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $output
if ($LASTEXITCODE -ne 0) { throw 'Map flight data tests failed.' }
