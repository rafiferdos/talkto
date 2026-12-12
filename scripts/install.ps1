# Builds a Native AOT Release of talkto and installs it for the current user (no admin needed).
#   app    -> %LOCALAPPDATA%\Programs\talkto\talkto.exe
#   engine -> %LOCALAPPDATA%\Programs\talkto\engine\   (copied from engine\build-engine; run scripts\engine-setup.ps1 first)
#   Start menu shortcut "talkto"; the Small model is downloaded if it is not there yet.
# Usage: pwsh scripts\install.ps1 [-Launch] [-SkipPublish]
param([switch]$Launch, [switch]$SkipPublish)
$ErrorActionPreference = 'Stop'

$repo    = Split-Path $PSScriptRoot -Parent
$dest    = Join-Path $env:LOCALAPPDATA 'Programs\talkto'
$publish = Join-Path $repo 'artifacts\publish'
$engSrc  = Join-Path $repo 'engine\build-engine\bin'

if (-not (Test-Path "$engSrc\Release\multimodal.exe")) { throw "Engine not built. Run scripts\engine-setup.ps1 first." }

if (-not $SkipPublish) {
    # The native AOT linker finds the MSVC toolchain through vswhere, which is not on PATH by default.
    $env:Path += ';' + (Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer')
    Remove-Item $publish -Recurse -Force -ErrorAction SilentlyContinue
    dotnet publish "$repo\src\Talkto.App" -c Release -r win-x64 -p:Platform=x64 -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
}

# Stop a running copy so its files can be replaced.
Get-Process talkto -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process multimodal, multimodal-server -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" } | Stop-Process -Force
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item "$publish\*" $dest -Recurse -Force
New-Item -ItemType Directory -Force "$dest\engine\bin\Release", "$dest\engine\bin\share\multimodal" | Out-Null
Copy-Item "$engSrc\Release\*" "$dest\engine\bin\Release" -Force
Copy-Item "$engSrc\share\multimodal\lanes.json" "$dest\engine\bin\share\multimodal" -Force

# Start menu shortcut
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'talkto.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk); $s.TargetPath = "$dest\talkto.exe"; $s.WorkingDirectory = $dest
$s.IconLocation = "$dest\Assets\AppIcon.ico"; $s.Description = 'Hold-to-talk dictation'; $s.Save()

# Model (about 600 MB, once). The engine keeps it in its own cache under %LOCALAPPDATA%\multimodal.
$env:MULTIMODAL_RUNNER_DIR = "$dest\engine\bin\Release"
& "$dest\engine\bin\Release\multimodal.exe" pull kitten-asr-small-enhanced:int4
if ($LASTEXITCODE -ne 0) { Write-Warning 'Model download failed; talkto will show an error on first use. Re-run this script when online.' }

"Installed to $dest"
"Start menu: $lnk"
if ($Launch) { Start-Process "$dest\talkto.exe" }
