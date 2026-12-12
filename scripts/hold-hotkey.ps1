# Holds Ctrl+Win for N seconds (default 10), then releases. Used to drive manual paste tests.
# Windows PowerShell 5.1:  powershell -File scripts\hold-hotkey.ps1 -Seconds 10
param([int]$Seconds = 10)
. "$PSScriptRoot\lib-keys.ps1"
[Kb]::Key(0x11, $false); [Kb]::Key(0x5B, $false)
Start-Sleep -Seconds $Seconds
[Kb]::Key(0x5B, $true); [Kb]::Key(0x11, $true)
