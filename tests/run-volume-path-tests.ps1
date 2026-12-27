param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDir 'SimplePlanes 2_Data\Managed'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\Smoke'
$mathDll = Join-Path $managed 'Unity.Mathematics.dll'
$coreDll = Join-Path $managed 'UnityEngine.CoreModule.dll'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$outDir = Join-Path $PSScriptRoot 'bin\volume-path'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$output = Join-Path $outDir 'VolumePathTests.exe'
$sources = 'MissileSmokePreset.cs', 'SmokeTrailHistory.cs', 'SmokeExhaustHeat.cs', 'NozzleLightField.cs', 'VolumePath.cs' |
    ForEach-Object { Join-Path $source $_ }
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 "/out:$output" "/reference:$mathDll" "/reference:$coreDll" "/reference:$framework\netstandard.dll" @sources (Join-Path $PSScriptRoot 'VolumePathTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Volume path test compilation failed.' }
Copy-Item -LiteralPath $mathDll -Destination $outDir -Force
Copy-Item -LiteralPath $coreDll -Destination $outDir -Force
$runtime = Join-Path $outDir 'VolumePathTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $output
if ($LASTEXITCODE -ne 0) { throw 'Volume path tests failed.' }
