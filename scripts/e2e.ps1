# End-to-end test of the INSTALLED app: hold Ctrl+Win, release, text appears in a test window.
# WARNING: this takes over the keyboard and focus for a few minutes (injects Ctrl+Win, focuses its own test window).
# The target is a window this script creates itself (e2e-sink.ps1, titled 'talkto-test-sink'). It is found by title AND process id,
# and no key is sent unless it really is the foreground window, so the script can never type into a window you have open.
# The microphone is replaced by the 10 s TTS clip through the TALKTO_TEST_AUDIO hook, so the run is reproducible.
# Run with Windows PowerShell 5.1 and -STA:  powershell -STA -File scripts\e2e.ps1 [-Runs 5]
# -HandsFree: instead of holding, tap twice (hands-free starts), press Shift (another key must NOT cancel it), wait, tap once more to stop.
# Measures: release -> text visible in the test window (UI Automation), the app's own release-to-paste log value,
#           and whether the original clipboard (text, then an image) is restored.
param([int]$Runs = 5, [int]$HoldSeconds = 10, [switch]$HandsFree, [string]$ShotPath)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
. "$PSScriptRoot\lib-keys.ps1"

$repo = Split-Path $PSScriptRoot -Parent
$exe  = Join-Path $env:LOCALAPPDATA 'Programs\talkto\talkto.exe'
$log  = Join-Path $env:LOCALAPPDATA 'talkto\logs\talkto.log'
$wav  = Join-Path $repo 'tests\fixtures\tts-10s.wav'
$expectStart = 'Please remind me to send the quarterly report'

Get-Process talkto, multimodal, multimodal-server -ErrorAction SilentlyContinue | Stop-Process -Force
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class Fg {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, System.Text.StringBuilder l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
}
"@
Start-Sleep 1; Remove-Item $log -ErrorAction SilentlyContinue
$env:TALKTO_TEST_AUDIO = $wav
Start-Process $exe | Out-Null
for ($i = 0; $i -lt 100 -and -not ((Test-Path $log) -and (Select-String $log -Pattern 'engine: ready' -Quiet)); $i++) { Start-Sleep -Milliseconds 100 }

$sink = Start-Process powershell -ArgumentList '-STA', '-NoProfile', '-File', (Join-Path $PSScriptRoot 'e2e-sink.ps1') -PassThru
$root = [Windows.Automation.AutomationElement]::RootElement
$win = $null
for ($i = 0; $i -lt 50 -and -not $win; $i++) {
    $win = $root.FindFirst([Windows.Automation.TreeScope]::Children, (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'talkto-test-sink')))
    if (-not $win) { Start-Sleep -Milliseconds 200 }
}
if (-not $win) { throw 'test window not found' }
if ($win.Current.ProcessId -ne $sink.Id) { throw "the window titled talkto-test-sink belongs to pid $($win.Current.ProcessId), not to the one this script started ($($sink.Id))" }
$hwnd = [IntPtr]$win.Current.NativeWindowHandle
$edit = $null
for ($i = 0; $i -lt 50 -and -not $edit; $i++) {   # the text box appears a moment after the window
    $edit = $win.FindFirst([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)   # the window's only child: its text box (a Pane to UI Automation)
    if (-not $edit) { Start-Sleep -Milliseconds 100 }
}
if (-not $edit) { Stop-Process -Id $sink.Id -Force -ErrorAction SilentlyContinue; throw 'test window has no text box' }

$editHwnd = [IntPtr]$edit.Current.NativeWindowHandle
function Get-SinkText {   # WM_GETTEXTLENGTH / WM_GETTEXT: the WinForms text box exposes no UI Automation value
    $len = [int][Fg]::SendMessage($editHwnd, 0x000E, [IntPtr]::Zero, [IntPtr]::Zero)
    $sb = New-Object System.Text.StringBuilder ($len + 1)
    [Fg]::SendMessage($editHwnd, 0x000D, [IntPtr]($len + 1), $sb) | Out-Null
    $sb.ToString()
}
function Clear-Sink { [Fg]::SendMessage($editHwnd, 0x000C, [IntPtr]::Zero, '') | Out-Null }   # WM_SETTEXT
function Focus-Sink {   # refuses to continue unless the test window really is in the foreground
    $ok = $false
    for ($i = 0; $i -lt 10 -and -not $ok; $i++) { [Kb]::SetForegroundWindow($hwnd) | Out-Null; Start-Sleep -Milliseconds 200; $ok = ([Fg]::GetForegroundWindow() -eq $hwnd) }
    if (-not $ok) { throw 'could not bring the test window to the foreground; not sending any keys' }
}

$results = @()
for ($r = 1; $r -le $Runs + 1; $r++) {
    $imageRun = ($r -eq $Runs + 1)
    Clear-Sink
    if ($imageRun) { $bmp = New-Object System.Drawing.Bitmap 40, 40; [System.Windows.Forms.Clipboard]::SetImage($bmp) }
    else { [System.Windows.Forms.Clipboard]::SetText("ORIGINAL-CLIPBOARD-$r") }
    Focus-Sink; Start-Sleep -Milliseconds 200

    if ($HandsFree) {
        foreach ($i in 1..2) { [Kb]::Key(0x11, $false); [Kb]::Key(0x5B, $false); Start-Sleep -Milliseconds 100; [Kb]::Key(0x5B, $true); [Kb]::Key(0x11, $true); Start-Sleep -Milliseconds 120 }   # two quick taps
        Start-Sleep -Milliseconds 500
        [Kb]::Key(0x10, $false); [Kb]::Key(0x10, $true)          # Shift: some other key while hands-free
        if ($ShotPath) {   # optional: a picture of the capsule while recording is latched
            Start-Sleep -Seconds 3
            $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
            $b = New-Object Drawing.Bitmap 400, 90; $g = [Drawing.Graphics]::FromImage($b)
            $g.CopyFromScreen([int]($wa.Left + ($wa.Width - 400) / 2), $wa.Bottom - 56 - 70, 0, 0, $b.Size); $g.Dispose(); $b.Save($ShotPath); $b.Dispose()
            Start-Sleep -Seconds ([Math]::Max(0, $HoldSeconds - 3))
        } else { Start-Sleep -Seconds $HoldSeconds }
        $release = [Diagnostics.Stopwatch]::StartNew()
        [Kb]::Key(0x11, $false); [Kb]::Key(0x5B, $false); Start-Sleep -Milliseconds 100; [Kb]::Key(0x5B, $true); [Kb]::Key(0x11, $true)   # one more tap stops it
    } else {
        [Kb]::Key(0x11, $false); [Kb]::Key(0x5B, $false)         # Ctrl+Win down
        Start-Sleep -Seconds $HoldSeconds
        $release = [Diagnostics.Stopwatch]::StartNew()
        [Kb]::Key(0x5B, $true); [Kb]::Key(0x11, $true)           # release
    }

    $text = ''
    while ($release.Elapsed.TotalSeconds -lt 15) { $text = Get-SinkText; if ($text -like "$expectStart*") { break }; Start-Sleep -Milliseconds 20 }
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
Stop-Process -Id $sink.Id -Force -ErrorAction SilentlyContinue   # only the test window this script started
Remove-Item Env:TALKTO_TEST_AUDIO -ErrorAction SilentlyContinue
Start-Process $exe | Out-Null                                    # leave the app running, as it was before the test
