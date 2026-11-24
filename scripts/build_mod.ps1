param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$Sts2GameDir = $env:STS2_GAME_DIR
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Sts2GameDir)) {
    $Sts2GameDir = 'D:\Steam\steamapps\common\Slay the Spire 2'
}

$sts2Dll = Join-Path $Sts2GameDir 'data_sts2_windows_x86_64\sts2.dll'
if (-not (Test-Path $sts2Dll)) {
    throw "Could not find sts2.dll at '$sts2Dll'. Pass -Sts2GameDir or set STS2_GAME_DIR."
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$modCsproj = Join-Path $repoRoot 'src\StaticSingleAnthony.Mod\StaticSingleAnthony.Mod.csproj'

Write-Host "[build_mod] Building StaticSingleAnthony.Mod ($Configuration) against '$Sts2GameDir'..."
& dotnet build $modCsproj -c $Configuration "-p:Sts2GameDir=$Sts2GameDir"
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE."
}

$outDir = Join-Path $repoRoot "src\StaticSingleAnthony.Mod\bin\$Configuration\net9.0"
Write-Host "[build_mod] Build succeeded -> $outDir"
