#Requires -Version 7.3
[CmdletBinding()]
param(
    [string]$GameDirectory = 'D:\Steam\steamapps\common\Slay the Spire 2',
    [string]$PublisherDirectory = (Join-Path $env:LOCALAPPDATA 'StaticSingleAnthonyWorkshop'),
    [ValidateSet('private', 'public', 'unlisted', 'friends_only')][string]$FirstVisibility = 'private',
    [switch]$DirectGitHub,
    [string]$PowerShellPath
)

$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDirectory).Path
if (!(Test-Path -LiteralPath (Join-Path $game 'data_sts2_windows_x86_64/sts2.dll') -PathType Leaf)) {
    throw 'The Windows STS2 installation is missing its reference DLLs.'
}
Get-Command git, dotnet -ErrorAction Stop | Out-Null
if (!$PowerShellPath) {
    # App-bundled hosts may move or lose their dependencies when their parent app updates.
    $systemPwsh = Join-Path $env:ProgramFiles 'PowerShell/7/pwsh.exe'
    $PowerShellPath = if (Test-Path -LiteralPath $systemPwsh -PathType Leaf) { $systemPwsh } else { Join-Path $PSHOME 'pwsh.exe' }
}
$pwsh = (Resolve-Path -LiteralPath $PowerShellPath).Path
& $pwsh -NoLogo -NoProfile -NonInteractive -Command 'if ($PSVersionTable.PSVersion -lt [version]"7.3") { exit 1 }'
if ($LASTEXITCODE -ne 0) { throw "Scheduled worker requires a working PowerShell 7.3+ at $pwsh." }
New-Item -ItemType Directory -Path $PublisherDirectory -Force | Out-Null
$root = (Resolve-Path -LiteralPath $PublisherDirectory).Path

$uploaderDir = Join-Path $root 'uploader-v0.2.0'
$uploader = Join-Path $uploaderDir 'ModUploader.exe'
if (!(Test-Path -LiteralPath $uploader -PathType Leaf)) {
    $zip = Join-Path $root 'ModUploader-win-x64.zip'
    $releaseUrl = 'https://github.com/megacrit/sts2-mod-uploader/releases/download/v0.2.0/ModUploader-win-x64.zip'
    Invoke-WebRequest -Uri $releaseUrl -OutFile $zip -TimeoutSec 120
    $expectedHash = '2b55c19cc5932235ca9dbd663ca07d04e5d5a0018402303199f9b4ec8ca06578'
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expectedHash) {
        throw 'The Mega Crit ModUploader archive did not match the pinned SHA-256.'
    }
    Expand-Archive -LiteralPath $zip -DestinationPath $uploaderDir -Force
    if (!(Test-Path -LiteralPath $uploader -PathType Leaf)) { throw 'The uploader archive had an unexpected layout.' }
}

$worker = Join-Path $root 'publish_workshop.ps1'
$launcher = Join-Path $root 'launch_workshop_publisher.js'
$wscript = (Resolve-Path -LiteralPath (Join-Path $env:WINDIR 'System32/wscript.exe')).Path
$config = Join-Path $root 'config.json'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'publish_workshop.ps1') -Destination $worker -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'show_workshop_progress.ps1') -Destination $root -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'launch_workshop_publisher.js') -Destination $launcher -Force
@{ gameDirectory = $game; uploader = $uploader; firstVisibility = $FirstVisibility; directGitHub = [bool]$DirectGitHub } |
    ConvertTo-Json | Set-Content -LiteralPath $config -Encoding utf8

$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$taskName = 'StaticSingleAnthony Workshop Publisher'
$task = @{
    TaskName = $taskName
    Action = New-ScheduledTaskAction -Execute $wscript -WorkingDirectory $root -Argument (
        '//B //Nologo "{0}" "{1}" "{2}" "{3}"' -f $launcher, $pwsh, $worker, $config)
    Trigger = @(
        New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 10)
        New-ScheduledTaskTrigger -AtLogOn -User $user
    )
    Principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    Settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 20) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
}
Register-ScheduledTask @task -Force | Out-Null
Write-Output "Installed $taskName for $user. Logs will be written to $root."
