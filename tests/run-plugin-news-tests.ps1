param(
    [Parameter(Mandatory)][string]$GameDir,
    [Parameter(Mandatory)][string]$Csc
)

$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GameDir 'SimplePlanes 2_Data/Managed'
$out = Join-Path $PSScriptRoot 'bin/news'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe = Join-Path $out 'PluginNewsTests.exe'
$json = Join-Path $managed 'Newtonsoft.Json.dll'
$sources = @('src/Updates/ReleaseNotice.cs', 'src/Updates/PluginNewsPanel.cs', 'tests/PluginNewsDoubles.cs',
    'tests/PluginNewsTests.cs' | ForEach-Object { Join-Path $project $_ })
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
& $Csc /nologo /target:exe /optimize+ /langversion:7.3 "/reference:$json" /reference:System.Net.Http.dll "/reference:$framework/netstandard.dll" "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Plugin news tests did not compile.' }
Copy-Item -LiteralPath $json -Destination $out -Force
$runtime = Join-Path $out 'PluginNewsTests.runtimeconfig.json'
'{"runtimeOptions":{"tfm":"net8.0","framework":{"name":"Microsoft.NETCore.App","version":"8.0.0"},"rollForward":"LatestMajor"}}' | Set-Content -Encoding Ascii -LiteralPath $runtime
& dotnet exec --runtimeconfig $runtime $exe
if ($LASTEXITCODE -ne 0) { throw 'Plugin news tests failed.' }

# The panel tests use small widget doubles. Check the private hooks against the installed game separately.
Add-Type -LiteralPath (Join-Path $GameDir 'BepInEx/core/Mono.Cecil.dll')
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'Game.dll'))
try {
    $news = $assembly.MainModule.GetType('Assets.Scripts.Menu.MainMenu.NewsScript')
    $menu = $assembly.MainModule.GetType('Assets.Scripts.Scenes.MainMenu.MainMenuUIScript')
    $settings = $assembly.MainModule.GetType('Assets.Scripts.UI.Settings.SettingsDialogScript')
    foreach ($target in @(@($news, 'OnWidgetInitialized', 'widget'), @($news, 'SetNewsText', 'text,notificationKey'),
        @($news, 'Start', ''), @($menu, 'OnNewsClicked', 'widget'), @($settings, 'BuildCategories', 'categories'))) {
        $method = @($target[0].Methods | Where-Object Name -eq $target[1])
        if ($method.Count -ne 1 -or (($method[0].Parameters | ForEach-Object Name) -join ',') -ne $target[2]) {
            throw "Missing game UI hook: $($target[1])"
        }
    }
    if ('_newsText' -notin $news.Fields.Name -or '_cachedWhatsNewText' -notin $news.Fields.Name) { throw 'Missing game news text fields.' }
    Write-Host 'Installed game news hooks and fields verified.'
}
finally { $assembly.Dispose() }
