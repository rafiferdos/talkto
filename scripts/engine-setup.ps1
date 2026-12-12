# Builds the Kitten-ASR engine (multimodal.cpp, CPU, Windows x64) from source.
# Follows packaging/runners.json -> platforms.windows-x64-cpu.kitten-asr in the engine repo.
# Needs: VS 2022 Build Tools (C++), CMake >= 3.28, Ninja not required, git.
# Usage: pwsh scripts/engine-setup.ps1 [-Jobs 8]
param([int]$Jobs = 8)
$ErrorActionPreference = 'Stop'

$repo = Split-Path $PSScriptRoot -Parent
$root = Join-Path $repo 'engine\multimodal.cpp'
$dl   = Join-Path $repo 'engine\downloads'
$sdk  = Join-Path $repo 'engine\sdk'
$dep  = Join-Path $repo 'engine\build-dep'
$app  = Join-Path $repo 'engine\build-engine'
$llamaPin = '9048bad8d6e3a0f9f1726e238e451181c7e02613'  # from tools/build_kitten_asr_sdk.sh

function Run([string]$exe, [string[]]$a) {
    Write-Host ">> $exe $($a -join ' ')" -ForegroundColor Cyan
    & $exe @a
    if ($LASTEXITCODE -ne 0) { throw "$exe failed with exit code $LASTEXITCODE" }
}

if (-not (Test-Path $root)) {
    Run git @('clone', '--depth', '1', 'https://github.com/KittenML/multimodal.cpp.git', $root)
}
$vcpkg = Join-Path $root 'build\vcpkg'
if (-not (Test-Path $vcpkg)) {
    Run git @('clone', '--depth', '1', '--branch', '2026.10.16', 'https://github.com/microsoft/vcpkg.git', $vcpkg)
}

# 1. vcpkg deps for multimodal-server
if (-not (Test-Path "$vcpkg\vcpkg.exe")) { Run "$vcpkg\bootstrap-vcpkg.bat" @('-disableMetrics') }
Run "$vcpkg\vcpkg.exe" @('install', 'boost-asio', 'boost-beast', 'nlohmann-json', '--triplet', 'x64-windows')

# 2. patched llama.cpp checkout
$llama = Join-Path $dl 'llama.cpp'
if (-not (Test-Path "$llama\ggml\include\ggml.h")) {
    New-Item -ItemType Directory -Force $llama | Out-Null
    Run git @('init', '-q', $llama)
    Run git @('-C', $llama, 'fetch', '--depth', '1', 'https://github.com/ggml-org/llama.cpp.git', $llamaPin)
    Run git @('-C', $llama, '-c', 'core.autocrlf=false', 'checkout', '--detach', 'FETCH_HEAD')
    Run git @('-C', $llama, 'apply', "$root\models\kitten_asr\kasr\llama.cpp.patch")
}

# 3. kasr SDK (kasr.dll + kasr.h)
Run cmake @('-S', "$root\models\kitten_asr\kasr", '-B', $dep, '-G', 'Visual Studio 17 2022', '-A', 'x64',
    "-DKASR_LLAMA_DIR=$llama", '-DGGML_HIP=OFF', '-DGGML_METAL=OFF', '-DGGML_VULKAN=OFF')
Run cmake @('--build', $dep, '--config', 'Release', '--parallel', $Jobs, '--target', 'kasr')
Run cmake @('--install', $dep, '--config', 'Release', '--component', 'sdk', '--prefix', $sdk)

# 4. multimodal (CLI) + multimodal-server with the kitten_asr plugin
Run cmake @('--preset', 'windows-cpu', '-S', $root, '-B', $app, '-DMM_MODELS=stub;kitten_asr',
    "-DCMAKE_TOOLCHAIN_FILE=$vcpkg\scripts\buildsystems\vcpkg.cmake", "-DMM_KITTEN_ASR_ROOT=$sdk",
    '-DCMAKE_CXX_FLAGS=/DWIN32 /D_WINDOWS /EHsc /GR /bigobj')  # server.cc hits MSVC C1128 without /bigobj
Run cmake @('--build', $app, '--config', 'Release', '--parallel', $Jobs, '--target', 'multimodal', 'multimodal-server')

# 5. Runtime layout the server expects: kasr.dll beside the exe, lanes.json at <bin>/../share/multimodal/.
# Without lanes.json the server only knows the stub models ("lanes.json has no active backend").
$bin = Join-Path $app 'bin\Release'
Copy-Item "$sdk\bin\kasr.dll" $bin -Force
$lanesDir = Join-Path $app 'bin\share\multimodal'
New-Item -ItemType Directory -Force $lanesDir | Out-Null
Copy-Item "$root\config\lanes.json" $lanesDir -Force

Write-Host "`nDone. Binaries:" -ForegroundColor Green
Get-ChildItem "$app\bin\Release" -Filter *.exe -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }
