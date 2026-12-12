# Idle/loaded resource measurements for the installed talkto (no UI interaction needed).
#   1. start talkto, 10 s settle, sample 30 s idle (model not loaded): CPU % and RAM of talkto + engine tree
#   2. POST the 10 s test clip to the engine to load the model, sample 20 s (model loaded, idle): CPU % and RAM
#   3. wait for the engine's 5 min keep-alive to unload the model, report how long it took and the RAM after
# Usage: pwsh scripts\resources.ps1 [-Out docs\results\resources.md]
param([string]$Out = 'docs\results\resources.md')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$exe  = Join-Path $env:LOCALAPPDATA 'Programs\talkto\talkto.exe'
$log  = Join-Path $env:LOCALAPPDATA 'talkto\logs\talkto.log'
$wav  = Join-Path $repo 'tests\fixtures\tts-10s.wav'
$cores = [Environment]::ProcessorCount

Get-Process talkto, multimodal, multimodal-server -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 1; Remove-Item $log -ErrorAction SilentlyContinue
$app = Start-Process $exe -PassThru
Start-Sleep 10

function Tree { @(Get-Process talkto, multimodal, multimodal-server -ErrorAction SilentlyContinue) }
function CpuSec($procs) { ($procs | ForEach-Object { $_.TotalProcessorTime.TotalSeconds } | Measure-Object -Sum).Sum }
function Sample([int]$seconds) {
    $t0 = Tree; $cpu0 = CpuSec $t0; $sw = [Diagnostics.Stopwatch]::StartNew()
    $peakWs = 0; $peakPriv = 0
    while ($sw.Elapsed.TotalSeconds -lt $seconds) {
        $t = Tree
        $peakWs = [math]::Max($peakWs, ($t | Measure-Object WorkingSet64 -Sum).Sum / 1MB)
        $peakPriv = [math]::Max($peakPriv, ($t | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB)
        Start-Sleep -Milliseconds 250
    }
    $cpu1 = CpuSec (Tree)
    $appNow = Get-Process talkto
    [pscustomobject]@{
        CpuPercentOfOneCore = [math]::Round(($cpu1 - $cpu0) / $sw.Elapsed.TotalSeconds * 100, 2)
        TalktoWsMB = [math]::Round($appNow.WorkingSet64 / 1MB, 1)
        TalktoPrivateMB = [math]::Round($appNow.PrivateMemorySize64 / 1MB, 1)
        TreeWsMB = [math]::Round(((Tree) | Measure-Object WorkingSet64 -Sum).Sum / 1MB, 1)
        TreePeakWsMB = [math]::Round($peakWs, 1)
        Processes = (Tree).Name -join ','
    }
}

$idle = Sample 30

# load the model through the app's own engine (port is in the log)
$port = [regex]::Match((Get-Content $log -Raw), 'on port (\d+)').Groups[1].Value
$sw = [Diagnostics.Stopwatch]::StartNew()
curl.exe -sS "http://127.0.0.1:$port/v1/audio/transcriptions" -F model=kitten-asr-small-enhanced:int4 -F "file=@$wav" -F response_format=json -F language=en -o NUL
$loadMs = $sw.ElapsedMilliseconds
$lastUse = Get-Date
$loaded = Sample 20

# wait for the keep-alive unload (runner process exits)
$unloadAfter = $null
while ((Get-Date) -lt $lastUse.AddMinutes(7)) {
    if (-not (Get-Process multimodal-server -ErrorAction SilentlyContinue)) { $unloadAfter = ((Get-Date) - $lastUse).TotalSeconds; break }
    Start-Sleep -Seconds 2
}
$after = Sample 5

$md = @"
# Resource measurements (installed Release AOT build)

Measured $(Get-Date -Format 'yyyy-MM-dd HH:mm') on Ryzen 7 7700 ($cores threads), Small int4 model. CPU is % of ONE core (100 = one core fully busy).

| state | CPU % (1 core) | talkto working set (MB) | talkto private (MB) | whole tree working set (MB) | whole tree peak (MB) | processes |
|---|---|---|---|---|---|---|
| idle, model not loaded (30 s) | $($idle.CpuPercentOfOneCore) | $($idle.TalktoWsMB) | $($idle.TalktoPrivateMB) | $($idle.TreeWsMB) | $($idle.TreePeakWsMB) | $($idle.Processes) |
| idle, model loaded (20 s) | $($loaded.CpuPercentOfOneCore) | $($loaded.TalktoWsMB) | $($loaded.TalktoPrivateMB) | $($loaded.TreeWsMB) | $($loaded.TreePeakWsMB) | $($loaded.Processes) |
| after keep-alive unload (5 s) | $($after.CpuPercentOfOneCore) | $($after.TalktoWsMB) | $($after.TalktoPrivateMB) | $($after.TreeWsMB) | $($after.TreePeakWsMB) | $($after.Processes) |

- First request (cold model load + 9.9 s clip) took $loadMs ms end to end.
- The model runner exited $(if ($unloadAfter) { "$([math]::Round($unloadAfter)) s" } else { 'NEVER (within 7 min)' }) after the last request (keep-alive is 5 min = 300 s).
"@
New-Item -ItemType Directory -Force (Split-Path (Join-Path $repo $Out)) | Out-Null
Set-Content (Join-Path $repo $Out) $md
$md
Get-Process talkto, multimodal, multimodal-server -ErrorAction SilentlyContinue | Stop-Process -Force
