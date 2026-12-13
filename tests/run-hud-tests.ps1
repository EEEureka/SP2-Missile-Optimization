param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)
$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path $PSScriptRoot -Parent) 'src/Hud'
$out = Join-Path $PSScriptRoot 'bin/hud'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$core = Join-Path $GameDir 'BepInEx/core'
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$sources = @("$src/MissileHudPatch.cs", "$src/MissileHudFrame.cs")
$references = 'UnityEngine.CoreModule', 'UnityEngine.TextRenderingModule', 'Game', 'Jundroo.Common' |
    ForEach-Object { "/reference:$managed/$_.dll" }
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$exe = Join-Path $out 'HudTests.exe'
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 /nowarn:0436 "/out:$exe" @references `
    "/reference:$framework/netstandard.dll" "/reference:$core/0Harmony.dll" @sources `
    "$PSScriptRoot/HudDoubles.cs" "$PSScriptRoot/HudTests.cs"
if ($LASTEXITCODE) { throw 'HUD tests did not compile.' }
$runtime = Join-Path $out 'HudTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' |
    Set-Content -LiteralPath $runtime -Encoding Ascii
& dotnet exec --runtimeconfig $runtime $exe $core $managed
if ($LASTEXITCODE) { throw 'HUD tests failed.' }

# Verify the actual UI types and the private HUD fields that Harmony reads.
$production = 'mscorlib','System','System.Core','netstandard','UnityEngine','UnityEngine.UI',
    'UnityEngine.UIModule','Jundroo.Packages' | ForEach-Object { "/reference:$managed/$_.dll" }
& $Csc /nologo /noconfig /nostdlib /target:library /langversion:7.3 "/out:$out/HudContract.dll" `
    @references @production "/reference:$core/0Harmony.dll" @sources
if ($LASTEXITCODE) { throw 'Installed SP2 HUD types did not compile.' }
Add-Type -LiteralPath "$core/Mono.Cecil.dll"
$game = [Mono.Cecil.ModuleDefinition]::ReadModule("$managed/Game.dll")
try {
    $box = $game.GetType('Assets.Scripts.Flight.UI.Targeting.TargetBoxScriptJuicy')
    $field = $box.Fields | Where-Object Name -eq '_sprite'
    $init = $box.Methods | Where-Object Name -eq 'Initialize'
    if ($field.FieldType.FullName -ne 'Jundroo.Juicy.Widgets.ImageWidget' -or
        $init.Body.Instructions.Operand -notcontains 'box' -or
        $init.Body.Instructions.Operand -notcontains 'target-lock-fill' -or
        $box.Methods.Name -notcontains 'Destroy') { throw 'The native HUD box contract has changed.' }
    foreach ($method in 'Start','LateUpdate') {
        $body = ($box.Methods | Where-Object Name -eq $method).Body
        $reads = @($body.Instructions.Operand | Where-Object {
            $_ -is [Mono.Cecil.MethodReference] -and $_.Name -eq 'get_Name' -and
            $_.DeclaringType.FullName -eq 'Assets.Scripts.Flight.Combat.Target'
        })
        if ($reads.Count -ne $(if ($method -eq 'Start') { 1 } else { 3 })) {
            throw "Unexpected native HUD name reads in $method."
        }
    }
    Write-Host 'PASS installed SP2 HUD types, target box, independent lock image and four name reads'
} finally { $game.Dispose() }

# Check the shipping FlightUI template as well as the simulated widget tree.
# Scan in overlapping blocks so a split tag is found without reading the whole file into memory.
$assets = [IO.File]::OpenRead((Join-Path $GameDir 'SimplePlanes 2_Data/resources.assets'))
try {
    $tag = '<Template templateId="target-box">'
    $buffer = [byte[]]::new(1024 * 1024)
    $template = $null
    while (($count = $assets.Read($buffer, 0, $buffer.Length)) -gt 0) {
        $start = [Text.Encoding]::ASCII.GetString($buffer, 0, $count).IndexOf($tag, [StringComparison]::Ordinal)
        if ($start -ge 0) {
            $assets.Position += $start - $count
            $count = $assets.Read($buffer, 0, $buffer.Length)
            $text = [Text.Encoding]::UTF8.GetString($buffer, 0, $count)
            $end = $text.IndexOf('</Template>', [StringComparison]::Ordinal)
            if ($end -ge 0) { $template = [xml]$text.Substring(0, $end + '</Template>'.Length) }
            break
        }
        if ($count -lt $buffer.Length) { break }
        $assets.Position -= $tag.Length - 1
    }
} finally { $assets.Dispose() }
if (!$template) { throw 'FlightUI target-box template missing.' }
$root = $template.SelectSingleNode('//Empty[@id="target-root-container"]')
$box = $root.SelectSingleNode('Image[@class="target-box-parent"]/Image[@id="box"]')
$shadow = $box.PreviousSibling
$lock = $root.SelectSingleNode('Image[@id="target-lock-fill"]')
if ($box.sprite -ne 'Sprites/Flight/IconTargetBox' -or $shadow.LocalName -ne 'Image' -or
    $shadow.id -or $shadow.sprite -ne $box.sprite -or $shadow.position -ne '1 -1' -or
    $shadow.color -ne 'Black' -or $shadow.colorAlpha -ne '0.5' -or $lock.sprite -ne 'Sprites/Flight/IconTargetLock') {
    throw 'FlightUI target-box no longer has the expected shadow and lock layout.'
}
Write-Host 'PASS installed FlightUI template, unnamed offset shadow, native box and independent lock image'
