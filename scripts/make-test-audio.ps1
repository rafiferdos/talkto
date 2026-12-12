# Windows PowerShell 5.1 only (System.Speech). Renders a text file to a 16 kHz mono 16-bit WAV.
# Usage: powershell -File scripts\make-test-audio.ps1 -TextFile tests\fixtures\ref-10s.txt -Out tests\fixtures\tts-10s.wav [-Rate 0]
param([Parameter(Mandatory)][string]$TextFile, [Parameter(Mandatory)][string]$Out, [int]$Rate = 0, [string]$Voice = 'Microsoft Zira Desktop')
Add-Type -AssemblyName System.Speech
$s = New-Object System.Speech.Synthesis.SpeechSynthesizer
$s.SelectVoice($Voice)
$s.Rate = $Rate
$fmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
$full = [IO.Path]::GetFullPath($Out)
$s.SetOutputToWaveFile($full, $fmt)
$s.Speak([IO.File]::ReadAllText([IO.Path]::GetFullPath($TextFile)).Trim())
$s.Dispose()
$len = (Get-Item $full).Length
"{0}: {1:N1} s, voice: {2}" -f $Out, (($len - 44) / 32000.0), $s.Voice.Name
