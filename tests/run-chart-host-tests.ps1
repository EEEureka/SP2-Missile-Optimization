param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc,
    [string]$UnityPath
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$core = Join-Path $GameDir 'BepInEx/core'
$out = Join-Path $PSScriptRoot 'bin/chart-host'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe = Join-Path $out 'ChartHostTests.exe'
$sources = @('ChartWindow','ChartInset','ChartInput','IslandChart','ChartManualSalvo','ChartOrbit' | ForEach-Object { Join-Path $repo "src/Map/$_.cs" })
$sources += @('ChartHostDoubles','ChartHostTests' | ForEach-Object { Join-Path $PSScriptRoot "$_.cs" })
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$unity = Join-Path $managed 'UnityEngine.CoreModule.dll'
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 /nowarn:0436,0067,0649 /reference:System.Numerics.dll "/reference:$framework/netstandard.dll" "/reference:$unity" "/reference:$core/0Harmony.dll" "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Chart host tests did not compile.' }
Copy-Item -LiteralPath $unity -Destination $out -Force
$runtime = Join-Path $out 'ChartHostTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe $core
if ($LASTEXITCODE -ne 0) { throw 'Chart host tests failed.' }

$scaleExe = Join-Path $out 'ChartUiScaleTests.exe'
$scaleSources = @((Join-Path $repo 'src/Map/ChartUiScale.cs'), (Join-Path $repo 'src/Map/ChartInset.cs'), (Join-Path $repo 'src/Map/ChartChat.cs'),
    (Join-Path $repo 'src/Map/TacticalChart.Chat.cs'), (Join-Path $repo 'src/Map/TacticalChart.Flight.cs'), (Join-Path $PSScriptRoot 'ChartFlightTests.cs'),
    (Join-Path $repo 'src/Map/ChartBarLayout.cs'), (Join-Path $PSScriptRoot 'ChartUiScaleTests.cs'))
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 /nowarn:0649 "/reference:$framework/netstandard.dll" "/reference:$unity" "/reference:$managed/Jundroo.Common.dll" "/reference:$core/BepInEx.dll" "/out:$scaleExe" @scaleSources
if ($LASTEXITCODE -ne 0) { throw 'Chart scale tests did not compile.' }
& dotnet exec --runtimeconfig $runtime $scaleExe $core $managed
if ($LASTEXITCODE -ne 0) { throw 'Chart scale tests failed.' }

$bindingExe = Join-Path $out 'ChartInsetBindingTests.exe'
$bindingRefs = 'Game', 'Rewired_Core', 'UnityEngine.CoreModule' |
    ForEach-Object { '/reference:' + (Join-Path $managed "$_.dll") }
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 "/reference:$framework/netstandard.dll" "/reference:$core/0Harmony.dll" @bindingRefs "/out:$bindingExe" (Join-Path $repo 'src/Map/ChartInsetBinding.cs') (Join-Path $PSScriptRoot 'ChartInsetBindingTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native PiP registration tests did not compile.' }
& dotnet exec --runtimeconfig $runtime $bindingExe $managed $core
if ($LASTEXITCODE -ne 0) { throw 'Native PiP registration tests failed.' }

# Confirm the private game entry points used by the replay, including stock camera input and actual shot dispatch.
Add-Type -LiteralPath (Join-Path $core 'Mono.Cecil.dll')
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'Game.dll'))
try {
    function Check-Callee([string]$type, [string]$caller, [string]$callee) {
        $entry = @($assembly.MainModule.GetType($type).Methods | Where-Object Name -eq $caller)
        if ($entry.Count -ne 1 -or -not ($entry[0].Body.Instructions.Operand |
            Where-Object { $_ -is [Mono.Cecil.MethodReference] -and $_.Name -eq $callee })) {
            throw "Installed game call missing: $type.$caller -> $callee"
        }
    }
    $camera = 'Assets.Scripts.Flight.Cameras.CameraManagerScript'
    Check-Callee $camera 'SwitchToNextViewMode' 'AdvanceToNextCamera'
    Check-Callee $camera 'AdvanceToNextCamera' 'SelectCamera'
    Check-Callee $camera 'SwitchToCamera' 'SelectCamera'
    Check-Callee $camera 'SwitchToViewMode' 'GetCameraControllerIndex'
    Check-Callee $camera 'SelectCamera' 'OnDeselected'
    Check-Callee $camera 'SelectCamera' 'OnSelected'
    Check-Callee $camera 'LateUpdate' 'UpdateCamera'
    Check-Callee $camera 'HandleInput' 'HandleInput'
    Check-Callee $camera 'HandleScroll' 'HandleScroll'
    Check-Callee 'Assets.Scripts.Flight.Cameras.OrbitCameraController' 'Update' 'get_CameraFocalPosition'
    Check-Callee 'Assets.Scripts.Flight.Cameras.TargetingPodCameraController' 'Update' 'get_mouseScrollDelta'
    Check-Callee 'Assets.Scripts.Flight.UI.Targeting.TargetBoxScriptJuicy' 'GetScreenPos' 'WorldToScreenPoint'
    Check-Callee 'Assets.Scripts.Flight.UI.FlightUIScript' 'UpdateMouseAsJoystick' 'GetMouseAsJoystickAxis'
    Check-Callee 'Assets.Scripts.Flight.UI.FlightUIScript' 'UpdateMouseLook' 'GetKeyDown'
    Check-Callee 'Assets.Scripts.UI.UserInterface' 'get_AllowKeyboardInputs' 'get_IsTextInputFocused'
    foreach ($call in @('ClampString', 'StripRichText', 'SendChatMessageToAllClients')) {
        Check-Callee 'Assets.Scripts.Flight.UI.MultiplayerChatScript' 'SendChatMessage' $call
    }
    $ui = $assembly.MainModule.GetType('Assets.Scripts.Flight.UI.FlightUIScript')
    if (($ui.Fields | Where-Object Name -eq '_controls').FieldType.FullName -ne 'Assets.Scripts.Craft.AircraftControls' -or
        ($ui.Fields | Where-Object Name -eq '_mouseAsJoystickWidget').FieldType.FullName -ne 'Assets.Scripts.Flight.UI.MouseAsJoystickWidget') {
        throw 'Installed joystick field signatures changed.'
    }
    Check-Callee 'Assets.Scripts.Flight.Combat.TargetingSystem' 'FireWeapon' 'CanFire'
    Check-Callee 'Assets.Scripts.Flight.Combat.TargetingSystem' 'FireWeapon' 'Fire'
    Check-Callee 'Assets.Scripts.Flight.Combat.MissileWeaponSystem' 'Fire' 'get_FireDelay'
    foreach ($item in @(@('WeaponSystem','_time'), @('MissileWeaponSystem','_fireTime'))) {
        $field = @($assembly.MainModule.GetType('Assets.Scripts.Flight.Combat.' + $item[0]).Fields | Where-Object Name -eq $item[1])
        if ($field.Count -ne 1 -or $field[0].FieldType.FullName -ne 'System.Single') { throw "Game clock field changed: $item" }
    }
    Write-Host 'PASS installed game camera, keyboard focus, chat and manual input contracts'
} finally { $assembly.Dispose() }

if (!$UnityPath) { return }
# Exercise the editor's native IMGUI focus and selection handling without a game or network session.
$editorManaged = Join-Path (Split-Path -Parent $UnityPath) 'Data\Managed\UnityEngine'
$refs = 'UnityEngine.CoreModule','UnityEngine.IMGUIModule','UnityEngine.TextRenderingModule',
    'UnityEngine.InputLegacyModule','UnityEditor.CoreModule','UnityEngine.UIElementsModule' |
    ForEach-Object { "/reference:$editorManaged\$_.dll" }
$compiled = Join-Path $out 'ChartChatProbe.dll'
& $Csc /optimize+ /target:library /nologo /langversion:7.3 "/out:$compiled" "/reference:$framework/netstandard.dll" @refs `
    "$repo\src\Map\ChartChat.cs" "$repo\src\Map\TacticalChart.Chat.cs" "$PSScriptRoot\ChartChatProbe.cs"
if ($LASTEXITCODE) { throw 'Chat probe compilation failed.' }
& "$PSScriptRoot\run-editor-probe.ps1" -UnityPath $UnityPath -Library $compiled -Log "$out\chat-imgui.log" `
    -Method 'SP2MissileOptimization.Map.ChartChatProbe.Run' -PassMarker 'CHART_IMGUI_PASS'
