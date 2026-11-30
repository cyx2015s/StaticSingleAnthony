#Requires -Version 7.3
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$LogPath,
    [Parameter(Mandatory)][int]$PublisherId,
    [Parameter(Mandatory)][string]$Tag
)

$ErrorActionPreference = 'Stop'
$Host.UI.RawUI.WindowTitle = "SSA Workshop $Tag"
$publisher = Get-Process -Id $PublisherId -ErrorAction SilentlyContinue
$stream = [IO.File]::Open($LogPath, 'Open', 'Read', 'ReadWrite')
$reader = [IO.StreamReader]::new($stream)
try {
    while ($true) {
        $finished = !$publisher -or $publisher.HasExited
        while (($line = $reader.ReadLine()) -ne $null) {
            Write-Host ($line.Replace([string][char]0, ''))
        }
        if ($finished) {
            break
        }
        Start-Sleep -Milliseconds 250
    }
} finally {
    $reader.Dispose()
}

Write-Host ""
Write-Host "Log saved to $LogPath"
Write-Host 'This window will close in 10 seconds.'
Start-Sleep -Seconds 10
