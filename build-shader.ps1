[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Build')][string]$UnityPath,
    [Parameter(Mandatory, ParameterSetName = 'Verify')][switch]$VerifyOnly
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'shader-project'
$bundleName = 'sp2-smoke-windows.bundle'
$bundle = Join-Path $PSScriptRoot "assets\$bundleName"
$proofPath = "$bundle.json"

function Get-SmokeInputHashes {
    $files = @(Get-ChildItem -LiteralPath (Join-Path $project 'Assets') -File -Recurse |
        Where-Object { $_.Extension -in '.cs', '.shader', '.compute', '.hlsl', '.hlsli', '.cginc' })
    $files += Get-Item -LiteralPath "$project\Packages\manifest.json", "$project\Packages\packages-lock.json",
        "$project\ProjectSettings\ProjectVersion.txt"
    $hashes = [ordered]@{}
    $hashes['../assets/IceClouds.png'] = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'assets\IceClouds.png')).Hash
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($file in ($files | Sort-Object FullName)) {
            $relative = $file.FullName.Substring($project.Length + 1).Replace('\', '/')
            # Git may check out the same sources with LF or CRLF.
            $text = [IO.File]::ReadAllText($file.FullName).Replace("`r`n", "`n")
            $bytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($text))
            $hashes[$relative] = [BitConverter]::ToString($bytes).Replace('-', '')
        }
    }
    finally { $sha.Dispose() }
    return $hashes
}

$inputs = Get-SmokeInputHashes
if ($VerifyOnly) {
    if (-not (Test-Path -LiteralPath $bundle -PathType Leaf) -or -not (Test-Path -LiteralPath $proofPath -PathType Leaf)) {
        throw 'Smoke bundle or verification record missing. Run build-shader.ps1 -UnityPath <Unity.exe>.'
    }
    $proof = Get-Content -LiteralPath $proofPath -Raw | ConvertFrom-Json
    if ($proof.unity -ne '6000.3.20f1' -or $proof.urp -ne '17.3.0' -or $proof.graphics -ne 'Direct3D11' -or
        $proof.probePassed -ne $true -or $proof.bundleSha256 -ne (Get-FileHash -LiteralPath $bundle -Algorithm SHA256).Hash) {
        throw 'Smoke bundle or toolchain verification failed. Rebuild the smoke bundle.'
    }
    if ($inputs.Count -ne @($proof.inputs.PSObject.Properties).Count) {
        throw 'Smoke project files changed. Rebuild the smoke bundle.'
    }
    foreach ($path in $inputs.Keys) {
        if ($inputs[$path] -ne $proof.inputs.$path) { throw "Rebuild the smoke bundle after changes to $path." }
    }
    return
}

if (-not (Test-Path -LiteralPath $UnityPath -PathType Leaf)) { throw "Unity editor missing: $UnityPath" }
# Keep Unity manifests and diagnostic logs out of the plugin assets directory.
$stage = Join-Path $PSScriptRoot "bin\smoke-build\$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$log = Join-Path $stage 'editor.log'
$arguments = @('-batchmode', '-force-d3d11', '-quit', '-projectPath', ('"' + $project + '"'),
    '-executeMethod', 'BuildSmokeBundle.Run', '-smokeOutput', ('"' + $stage + '"'), '-logFile', ('"' + $log + '"'))
Write-Host "Unity smoke build log: $log"
$editor = Start-Process -FilePath $UnityPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
$editor.WaitForExit()
if ($editor.ExitCode -ne 0 -or -not (Select-String -LiteralPath $log -Quiet -SimpleMatch 'SP2_SMOKE_BUNDLE_VERIFIED')) {
    throw "Unity smoke bundle build or GPU probe failed. See $log"
}
if (($inputs | ConvertTo-Json -Compress) -cne ((Get-SmokeInputHashes) | ConvertTo-Json -Compress)) {
    throw 'Smoke inputs changed during compilation. Run the shader build again.'
}

$staged = Join-Path $stage $bundleName
$proof = [ordered]@{
    unity = '6000.3.20f1'
    urp = '17.3.0'
    graphics = 'Direct3D11'
    probePassed = $true
    bundleSha256 = (Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash
    inputs = $inputs
}
[IO.File]::WriteAllText("$staged.json", ($proof | ConvertTo-Json -Depth 4) + "`n")
Move-Item -LiteralPath $staged -Destination $bundle -Force
Move-Item -LiteralPath "$staged.json" -Destination $proofPath -Force
Write-Host "Verified smoke bundle: $bundle"
