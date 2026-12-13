# Builds one more engine runner from source, following packaging/runners.json (platforms.windows-x64-cpu.<runner>) in the engine repo,
# and installs it where the engine looks for it: engine\build-engine\bin\Release\<runner>\multimodal-server.exe (+ its DLLs).
# Run scripts\engine-setup.ps1 first (it clones the engine and vcpkg and builds the Kitten runner).
# Runners: whisper (whisper-turbo), gguf-asr (parakeet, qwen3-asr). The Kitten models need no extra runner.
# Usage: pwsh scripts\engine-runner.ps1 -Runner whisper [-Jobs 4]
param([Parameter(Mandatory)][ValidateSet('whisper', 'gguf-asr')][string]$Runner, [int]$Jobs = 4)
$ErrorActionPreference = 'Stop'

$repo = Split-Path $PSScriptRoot -Parent
$root = Join-Path $repo 'engine\multimodal.cpp'
$vars = @{
    root      = $root
    build     = Join-Path $repo "engine\build-$Runner"
    sdk       = Join-Path $repo "engine\sdk-$Runner"
    downloads = Join-Path $repo 'engine\downloads'
    jobs      = "$Jobs"
}
$recipe = (Get-Content (Join-Path $root 'packaging\runners.json') -Raw | ConvertFrom-Json).platforms.'windows-x64-cpu'.$Runner
if (-not $recipe) { throw "no recipe for $Runner in runners.json" }

function Expand([string]$s) { foreach ($k in $vars.Keys) { $s = $s.Replace('${' + $k + '}', ($vars[$k] -replace '\\', '/')) }; $s }
function Step([object[]]$cmd) {
    $a = @($cmd | ForEach-Object { Expand $_ })
    # MSVC C1128 (too many sections) hits server.cc without /bigobj; the recipe's configure step does not pass it.
    if ($a[0] -eq 'cmake' -and $a -contains '--preset') { $a += @('-S', $vars.root.Replace('\', '/'), '-DCMAKE_CXX_FLAGS=/DWIN32 /D_WINDOWS /EHsc /GR /bigobj') }
    Write-Host ">> $($a -join ' ')" -ForegroundColor Cyan
    & $a[0] @($a | Select-Object -Skip 1)
    if ($LASTEXITCODE -ne 0) { throw "$($a[0]) failed with exit code $LASTEXITCODE" }
}

New-Item -ItemType Directory -Force $vars.downloads | Out-Null
if (-not (Test-Path "$($vars.sdk)")) { foreach ($s in $recipe.sdk) { Step $s } } else { Write-Host "SDK for $Runner already built, skipping." }
Step $recipe.configure
Step $recipe.build

$out = Join-Path $repo "engine\build-engine\bin\Release\$Runner"
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item (Join-Path $vars.build 'bin\Release\*') $out -Recurse -Force
if (Test-Path "$($vars.sdk)\bin") { Copy-Item "$($vars.sdk)\bin\*.dll" $out -Force }
# A runner in a subfolder reads lanes.json from <its folder>\..\share\multimodal, which is <bin>\Release\share\multimodal.
$lanes = Join-Path $repo 'engine\build-engine\bin\Release\share\multimodal'
New-Item -ItemType Directory -Force $lanes | Out-Null
Copy-Item (Join-Path $root 'config\lanes.json') $lanes -Force
Write-Host "`nInstalled the $Runner runner to $out" -ForegroundColor Green
Get-ChildItem $out | Select-Object Name, Length
