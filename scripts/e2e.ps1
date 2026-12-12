# End-to-end test of the INSTALLED app: hold Ctrl+Win, release, text appears in Notepad.
# WARNING: this takes over the keyboard and focus for a few minutes (injects Ctrl+Win, focuses Notepad).
# The microphone is replaced by the 10 s TTS clip through the TALKTO_TEST_AUDIO hook, so the run is reproducible.
# Run with Windows PowerShell 5.1 and -STA:  powershell -STA -File scripts\e2e.ps1 [-Runs 5]
# Measures: release -> text visible in Notepad (UI Automation), the app's own release-to-paste log value,
#           and whether the original clipboard (text, then an image) is restored.
param([int]$Runs = 5, [int]$HoldSeconds = 10)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
. "$PSScriptRoot\lib-keys.ps1"

$repo = Split-Path $PSScriptRoot -Parent
$exe  = Join-Path $env:LOCALAPPDATA 'Programs\talkto\talkto.exe'
$log  = Join-Path $env:LOCALAPPDATA 'talkto\logs\talkto.log'
$wav  = Join-Path $repo 'tests\fixtures\tts-10s.wav'
$expectStart = 'Please remind me to send the quarterly report'

Get-Process talkto, multimodal, multimodal-server -ErrorAction SilentlyContinue | Stop-Process -Force
$notepadBefore = @(Get-Process notepad -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })   # never touch Notepad windows that were already open
Start-Sleep 1; Remove-Item $log -ErrorAction SilentlyContinue
$env:TALKTO_TEST_AUDIO = $wav
Start-Process $exe | Out-Null
for ($i = 0; $i -lt 100 -and -not ((Test-Path $log) -and (Select-String $log -Pattern 'engine: ready' -Quiet)); $i++) { Start-Sleep -Milliseconds 100 }

Start-Process notepad | Out-Null; Start-Sleep 2
$root = [Windows.Automation.AutomationElement]::RootElement
$win = $null
for ($i = 0; $i -lt 50 -and -not $win; $i++) {
    $win = $root.FindFirst([Windows.Automation.TreeScope]::Children, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ClassNameProperty, 'Notepad')))
    if (-not $win) { Start-Sleep -Milliseconds 200 }
}
if (-not $win) { throw 'Notepad window not found' }

function Get-NotepadText {
    $doc = $win.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.OrCondition(
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Document)),
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Edit)))))
    if (-not $doc) { return '' }
    $tp = $null
    if ($doc.TryGetCurrentPattern([Windows.Automation.TextPattern]::Pattern, [ref]$tp)) { return $tp.DocumentRange.GetText(-1) }
    $vp = $null
    if ($doc.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern, [ref]$vp)) { return $vp.Current.Value }
    ''
}
function Clear-Notepad { [Kb]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait('^a'); [System.Windows.Forms.SendKeys]::SendWait('{DEL}'); Start-Sleep -Milliseconds 200 }

$results = @()
for ($r = 1; $r -le $Runs + 1; $r++) {
    $imageRun = ($r -eq $Runs + 1)
    Clear-Notepad
    if ($imageRun) { $bmp = New-Object System.Drawing.Bitmap 40, 40; [System.Windows.Forms.Clipboard]::SetImage($bmp) }
    else { [System.Windows.Forms.Clipboard]::SetText("ORIGINAL-CLIPBOARD-$r") }
    [Kb]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle) | Out-Null; Start-Sleep -Milliseconds 400

    [Kb]::Key(0x11, $false); [Kb]::Key(0x5B, $false)             # Ctrl+Win down
    Start-Sleep -Seconds $HoldSeconds
    $release = [Diagnostics.Stopwatch]::StartNew()
    [Kb]::Key(0x5B, $true); [Kb]::Key(0x11, $true)               # release

    $text = ''
    while ($release.Elapsed.TotalSeconds -lt 15) { $text = Get-NotepadText; if ($text -like "$expectStart*") { break }; Start-Sleep -Milliseconds 20 }
    $ms = [math]::Round($release.Elapsed.TotalMilliseconds)
    Start-Sleep -Seconds 1                                       # let the clipboard restore finish
    $restored = if ($imageRun) { [System.Windows.Forms.Clipboard]::ContainsImage() } else { [System.Windows.Forms.Clipboard]::GetText() -eq "ORIGINAL-CLIPBOARD-$r" }
    $results += [pscustomobject]@{ Run = $r; Kind = $(if ($imageRun) { 'image clipboard' } else { 'text clipboard' }); PasteOk = ($text -like "$expectStart*"); ReleaseToTextMs = $ms; ClipboardRestored = $restored }
}

$results | Format-Table -AutoSize
"app log (per-stage timing):"; Select-String $log -Pattern 'dictation: #' | ForEach-Object { $_.Line }
$ok = $results | Where-Object { $_.Kind -eq 'text clipboard' -and $_.PasteOk } | ForEach-Object { $_.ReleaseToTextMs } | Sort-Object
if ($ok) { "median release->text (text runs): $($ok[[int]($ok.Count / 2)]) ms, min $($ok[0]), max $($ok[-1])" }

Get-Process talkto, multimodal, multimodal-server -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process notepad -ErrorAction SilentlyContinue | Where-Object { $notepadBefore -notcontains $_.Id } | Stop-Process -Force   # only the Notepad this script opened
