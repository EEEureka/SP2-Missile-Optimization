param([Parameter(Mandatory)][string]$Csc)
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
$outDir = Join-Path $PSScriptRoot 'bin\contact-lifecycle'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$output = Join-Path $outDir 'ContactLifecycleTests.exe'
$inputs = @(
    "$source\WeaponRadarTargetRegistry.cs"
    "$source\WeaponTargetValidity.cs"
    "$source\WeaponRadarTargetFirePatch.cs"
    "$source\ExplosiveWeaponBaseOnUpdatePatch.cs"
    "$source\Engagement\TargetLifecycle.cs"
    "$PSScriptRoot\ContactLifecycleDoubles.cs"
    "$PSScriptRoot\ContactLifecycleTests.cs"
)
& $Csc /nologo /target:exe /langversion:7.3 /optimize+ /nowarn:0649,0067 "/out:$output" @inputs
if ($LASTEXITCODE -ne 0) { throw 'Contact lifecycle test compilation failed.' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Contact lifecycle tests failed.' }
