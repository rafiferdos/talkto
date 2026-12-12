# A tiny window whose only job is to receive test pastes (used by e2e.ps1). It belongs to its own process, so a test can
# never touch a window the user has open. Closes itself after -Seconds.
param([int]$Seconds = 300)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$f = New-Object Windows.Forms.Form
$f.Text = 'talkto-test-sink'; $f.StartPosition = 'Manual'; $f.Location = New-Object Drawing.Point(60, 60); $f.Size = New-Object Drawing.Size(560, 220)
$t = New-Object Windows.Forms.TextBox; $t.Multiline = $true; $t.Dock = 'Fill'; $t.Font = New-Object Drawing.Font('Segoe UI', 11)
$f.Controls.Add($t)
$timer = New-Object Windows.Forms.Timer; $timer.Interval = $Seconds * 1000; $timer.Add_Tick({ $f.Close() }); $timer.Start()
$f.Add_Shown({ $f.Activate(); $t.Focus() })
[Windows.Forms.Application]::Run($f)
