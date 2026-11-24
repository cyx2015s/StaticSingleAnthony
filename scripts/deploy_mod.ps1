param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$Sts2GameDir = $env:STS2_GAME_DIR,

    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Sts2GameDir)) {
    $Sts2GameDir = 'D:\Steam\steamapps\common\Slay the Spire 2'
}

$running = Get-Process -Name 'SlayTheSpire2' -ErrorAction SilentlyContinue
if ($running) {
    throw "SlayTheSpire2.exe is currently running (PID: $($running.Id -join ', ')). Close the game before deploying so StaticSingleAnthony.dll is not locked."
}

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build_mod.ps1') -Configuration $Configuration -Sts2GameDir $Sts2GameDir
}

$buildOutDir = Join-Path $repoRoot "src\StaticSingleAnthony.Mod\bin\$Configuration\net9.0"
$targetModDir = Join-Path $Sts2GameDir 'mods\StaticSingleAnthony'
New-Item -ItemType Directory -Force -Path $targetModDir | Out-Null

$artifacts = @(
    'StaticSingleAnthony.dll',
    'StaticSingleAnthony.pdb',
    'StaticSingleAnthony.json'
)

foreach ($file in $artifacts) {
    $src = Join-Path $buildOutDir $file
    if (-not (Test-Path $src)) {
        throw "Expected build artifact missing: '$src'"
    }
    $dst = Join-Path $targetModDir $file
    Copy-Item -Path $src -Destination $dst -Force
}

Write-Host "[deploy_mod] Deployed StaticSingleAnthony ($Configuration) to '$targetModDir':"
Get-ChildItem -Path $targetModDir | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
