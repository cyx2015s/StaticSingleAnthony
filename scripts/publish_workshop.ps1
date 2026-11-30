#Requires -Version 7.3
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ConfigPath)

$ErrorActionPreference = 'Stop'
$repo = 'cyx2015s/StaticSingleAnthony'
$remote = "https://github.com/$repo.git"
$api = "https://api.github.com/repos/$repo"
$manifestPath = 'src/StaticSingleAnthony.Mod/StaticSingleAnthony.json'
$idPattern = '^[1-9][0-9]{0,19}$'

function Invoke-Checked {
    param([string]$Command, [string[]]$Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command exited with code $LASTEXITCODE." }
}

function Get-PublicGitHubJson {
    param([string]$Uri, [switch]$AllowNotFound)
    $request = @{
        Uri = $Uri
        Headers = @{ Accept = 'application/vnd.github+json' }
        TimeoutSec = 30
        NoProxy = [bool]$config.directGitHub
    }
    $json = Invoke-RestMethod @request -SkipHttpErrorCheck -StatusCodeVariable status
    if ($AllowNotFound -and $status -eq 404) { return $null }
    if ($status -ne 200) { throw "GitHub API returned HTTP $status. $($json.message)" }
    return $json
}

$root = Split-Path -Parent (Resolve-Path -LiteralPath $ConfigPath).Path
$config = Get-Content -LiteralPath $ConfigPath -Raw | ConvertFrom-Json
$workspace = Join-Path $root 'workspace'
$statePath = Join-Path $root 'published.json'
$itemIdPath = Join-Path $workspace 'mod_id.txt'
$pendingPath = Join-Path $root 'item-creation-pending.txt'
$lock = [IO.File]::Open((Join-Path $root 'publish.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    Start-Transcript -LiteralPath (Join-Path $root 'last-run.log') | Out-Null
    $release = Get-PublicGitHubJson "$api/releases/latest" -AllowNotFound
    if ($null -eq $release) {
        Write-Output 'Waiting for the first stable GitHub Release.'
        return
    }
    $tag = [string]$release.tag_name
    if ($release.draft -or $release.prerelease -or $tag -cnotmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
        Write-Output 'The latest GitHub Release is not an eligible stable version.'
        return
    }

    $published = if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    }
    if ($published -and [version]$tag.Substring(1) -le [version]$published.version) {
        Write-Output "$tag has already been published or superseded."
        return
    }

    $commit = [string](Get-PublicGitHubJson "$api/commits/$tag").sha
    if ($commit -cnotmatch '^[0-9a-f]{40}$') { throw 'GitHub did not resolve the release tag to a commit SHA.' }
    $runs = Get-PublicGitHubJson "$api/actions/workflows/ci.yml/runs?event=release&head_sha=$commit&per_page=10"
    $verified = $runs.workflow_runs | Where-Object {
        $_.head_sha -ceq $commit -and $_.event -eq 'release' -and
        $_.status -eq 'completed' -and $_.conclusion -eq 'success'
    } | Select-Object -First 1
    if ($null -eq $verified) {
        Write-Output "$tag is waiting for a successful release CI run."
        return
    }

    $sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
    if (!(Get-Process -Name steam -ErrorAction SilentlyContinue | Where-Object SessionId -eq $sessionId)) {
        Write-Output "$tag is ready. Waiting for Steam in the publisher's Windows session."
        return
    }

    $itemId = if (Test-Path -LiteralPath $itemIdPath -PathType Leaf) {
        (Get-Content -LiteralPath $itemIdPath -Raw).Trim()
    }
    $creating = $null -eq $itemId
    if ($creating -and (Test-Path -LiteralPath $pendingPath)) {
        throw 'A first upload was attempted. Check the uploader log and recover mod_id.txt before attempting item creation again.'
    }
    if (!$creating -and $itemId -cnotmatch $idPattern) { throw 'The publisher workspace has an invalid mod_id.txt.' }
    if ($published -and ($creating -or $itemId -cne $published.itemId)) {
        throw 'The workspace Workshop item ID differs from the saved publication state.'
    }
    $initializing = $creating -or (!$published -and (Test-Path -LiteralPath $pendingPath))

    $publishLog = Join-Path $root 'last-publish.log'
    $progressViewer = Join-Path $PSScriptRoot 'show_workshop_progress.ps1'
    Write-Host "Publishing $tag. See $publishLog for progress."
    Stop-Transcript | Out-Null
    Start-Transcript -LiteralPath $publishLog -UseMinimalHeader | Out-Null
    try {
        $arguments = '-NoLogo -NoProfile -File "{0}" -LogPath "{1}" -PublisherId {2} -Tag "{3}"' -f $progressViewer, $publishLog, $PID, $tag
        Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -ArgumentList $arguments -WindowStyle Normal
    } catch {
        Write-Warning "Could not open the progress window. $($_.Exception.Message)"
    }

    Write-Host "Fetching verified release $tag ($commit)..."
    $source = Join-Path $root 'source'
    if (!(Test-Path -LiteralPath (Join-Path $source '.git'))) {
        Invoke-Checked git @('init', $source)
    }
    $tagRef = '+refs/tags/{0}:refs/tags/{0}' -f $tag
    Invoke-Checked git @('-C', $source, 'fetch', '--no-tags', $remote, '+refs/heads/master:refs/remotes/ssa/master', $tagRef)
    $fetched = (Invoke-Checked git @('-C', $source, 'rev-parse', "refs/tags/$tag^{commit}")).Trim()
    if ($fetched -cne $commit) { throw 'The release tag changed after verification.' }
    Invoke-Checked git @('-C', $source, 'merge-base', '--is-ancestor', $commit, 'refs/remotes/ssa/master')
    Invoke-Checked git @('-C', $source, 'checkout', '--detach', '--force', $commit)

    $manifest = Get-Content -LiteralPath (Join-Path $source $manifestPath) -Raw | ConvertFrom-Json
    if ($manifest.id -cne 'StaticSingleAnthony' -or $tag -cne "v$($manifest.version)" -or
        !$manifest.has_dll -or $manifest.has_pck) {
        throw 'The tagged manifest does not match the expected SSA package.'
    }
    $preview = Get-Item -LiteralPath (Join-Path $source 'workshop/image.png')
    if ($preview.PSIsContainer -or $preview.Length -ge 1MB) { throw 'workshop/image.png must be smaller than 1 MB.' }
    $project = Join-Path $source 'src/StaticSingleAnthony.Mod/StaticSingleAnthony.Mod.csproj'
    $build = Join-Path $root 'build'
    $gameRelease = Get-Content -LiteralPath (Join-Path $config.gameDirectory 'release_info.json') -Raw | ConvertFrom-Json
    if ([string]$gameRelease.version -cnotmatch '^v?([0-9]+\.[0-9]+\.[0-9]+)$') {
        throw "Cannot select the RitsuLib references for installed game version '$($gameRelease.version)'."
    }
    $gameVersion = $Matches[1]
    Write-Host "Building the Release package against game API $gameVersion..."
    $env:DOTNET_CLI_FORCE_UTF8_ENCODING = '1'
    Invoke-Checked dotnet @('build', $project, '-c', 'Release', '--output', $build, '--tl:off',
        "-p:Version=$($manifest.version)", "-p:Sts2GameDir=$($config.gameDirectory)",
        "-p:RitsuLibReferenceTarget=$gameVersion")

    $content = Join-Path $workspace 'content'
    New-Item -ItemType Directory -Force -Path $content | Out-Null
    $packageFiles = @('StaticSingleAnthony.dll', 'StaticSingleAnthony.json')
    foreach ($existing in Get-ChildItem -LiteralPath $content -Force) {
        if ($existing.PSIsContainer -or $existing.Name -cnotin $packageFiles) {
            throw "Unexpected file in the upload directory: $($existing.Name)"
        }
    }
    foreach ($file in $packageFiles) {
        Copy-Item -LiteralPath (Join-Path $build $file) -Destination $content -Force
    }
    Copy-Item -LiteralPath $preview.FullName -Destination (Join-Path $workspace 'image.png') -Force

    $sha = $commit.Substring(0, 12)
    $metadata = @{
        dependencies = @([long]3747602295)
        changeNote = "$tag ($sha) — https://github.com/$repo/releases/tag/$tag"
    }
    if ($initializing) {
        $metadata.title = 'StaticSingleAnthony · 静态单东尼'
        $metadata.description = [string]$manifest.description
        $metadata.visibility = $config.firstVisibility
    }
    $metadata | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $workspace 'workshop.json') -Encoding utf8
    if ($creating) {
        "First creation attempt for $tag ($commit)" | Set-Content -LiteralPath $pendingPath -Encoding utf8
    }
    Write-Host 'Uploading to Steam Workshop...'
    Push-Location -LiteralPath $workspace
    try {
        Invoke-Checked $config.uploader @('upload', '-w', $workspace)
    } finally {
        Pop-Location
    }
    $uploadedId = (Get-Content -LiteralPath $itemIdPath -Raw).Trim()
    if ($uploadedId -cnotmatch $idPattern -or (!$creating -and $uploadedId -cne $itemId)) {
        throw 'The uploader did not report the expected Workshop item ID.'
    }
    @{ version = [string]$manifest.version; commit = $commit; itemId = $uploadedId } |
        ConvertTo-Json | Set-Content -LiteralPath "$statePath.tmp" -Encoding utf8
    Move-Item -LiteralPath "$statePath.tmp" -Destination $statePath -Force
    if (Test-Path -LiteralPath $pendingPath) { Remove-Item -LiteralPath $pendingPath }
    Write-Host "Published $tag ($sha) to Steam Workshop item $uploadedId."
} catch {
    Write-Host "Publication check failed. $($_.Exception.Message)"
    throw
} finally {
    try { Stop-Transcript | Out-Null } finally { $lock.Dispose() }
}
