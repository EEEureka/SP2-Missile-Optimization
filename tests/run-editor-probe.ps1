param(
    [Parameter(Mandatory)][string]$UnityPath,
    [Parameter(Mandatory)][string]$Library,
    [Parameter(Mandatory)][string]$Method,
    [Parameter(Mandatory)][string]$Log,
    [Parameter(Mandatory)][string]$PassMarker,
    [string[]]$ExtraArguments = @()
)
$ErrorActionPreference = 'Stop'
$project = Join-Path (Split-Path $PSScriptRoot -Parent) 'shader-project'
$editorDir = Join-Path $project 'Assets\Generated\Editor'
New-Item -ItemType Directory -Force -Path $editorDir | Out-Null
$probe = Join-Path $editorDir (Split-Path -Leaf $Library)
$hash = (Get-FileHash -LiteralPath $Library).Hash
$arguments = @('-batchmode','-force-d3d11','-quit','-projectPath',('"' + $project + '"'),
    '-executeMethod',$Method,'-logFile',('"' + $Log + '"')) + $ExtraArguments

# Only one Unity process may use this project. Never overwrite a staged DLL.
[IO.File]::Copy($Library, $probe, $false)
try {
    $editor = Start-Process -FilePath $UnityPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $editor.WaitForExit()
    Select-String -LiteralPath $Log -Pattern 'PUFF_RENDER|CHART_IMGUI|NATIVE_CHART|Exception:' |
        Select-Object -ExpandProperty Line
    if ($editor.ExitCode -ne 0 -or !(Select-String -LiteralPath $Log -SimpleMatch $PassMarker -Quiet)) {
        throw "Editor test $Method failed. See $Log"
    }
} finally {
    if ((Test-Path -LiteralPath $probe -PathType Leaf) -and (Get-FileHash -LiteralPath $probe).Hash -eq $hash) {
        Remove-Item -LiteralPath $probe
    }
}
