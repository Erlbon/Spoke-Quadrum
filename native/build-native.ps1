# Compiles native\openuu_win_media.cpp (MIT, onekb/OpenUU) into native\out\quadrum_media.dll (x64).
# Uses MSVC (cl.exe / vcvars64.bat) or LLVM-MinGW clang++. Zero external dependencies.
param(
    [string]$OutDir = ""
)

$ErrorActionPreference = "Stop"
$NativeDir = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $NativeDir "out"
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$CppSrc = Join-Path $NativeDir "openuu_win_media.cpp"
$DllOut = Join-Path $OutDir "quadrum_media.dll"

if (-not (Test-Path $CppSrc)) {
    throw "Missing native source: $CppSrc"
}

function Find-VcVars64 {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $installs = & $vswhere -all -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        foreach ($inst in $installs) {
            $bat = Join-Path $inst "VC\Auxiliary\Build\vcvars64.bat"
            if (Test-Path $bat) { return $bat }
        }
    }
    foreach ($candidate in @(
        "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files (x86)\Microsoft Visual Studio\2019\BuildTools\VC\Auxiliary\Build\vcvars64.bat",
        "C:\Program Files (x86)\Microsoft Visual Studio\2019\Community\VC\Auxiliary\Build\vcvars64.bat"
    )) {
        if (Test-Path $candidate) { return $candidate }
    }
    return $null
}

$msvcCl = Get-Command "cl.exe" -ErrorAction SilentlyContinue
$vcvars = if (-not $msvcCl) { Find-VcVars64 } else { $null }
$mingwClang = Get-Command "x86_64-w64-mingw32-clang++.exe" -ErrorAction SilentlyContinue

$libs = "mfplat.lib mf.lib mfuuid.lib d3d11.lib dxgi.lib dwmapi.lib gdi32.lib user32.lib ole32.lib oleaut32.lib strmiids.lib winmm.lib mmdevapi.lib uuid.lib"

if ($msvcCl) {
    Write-Host "==> Compiling quadrum_media.dll with cl.exe..."
    Push-Location $OutDir
    try {
        & $msvcCl.Source /nologo /O2 /EHsc /std:c++17 /DUNICODE /D_UNICODE /LD $CppSrc "/Fe:$DllOut" $libs.Split(' ')
        if ($LASTEXITCODE -ne 0) { throw "cl.exe failed with exit code $LASTEXITCODE" }
    } finally {
        Pop-Location
    }
}
elseif ($vcvars) {
    Write-Host "==> Compiling quadrum_media.dll via $vcvars..."
    $cmd = "call `"$vcvars`" >nul && cd /d `"$OutDir`" && cl.exe /nologo /O2 /EHsc /std:c++17 /DUNICODE /D_UNICODE /LD `"$CppSrc`" /Fe:`"$DllOut`" $libs"
    & cmd.exe /c $cmd
    if ($LASTEXITCODE -ne 0) { throw "MSVC compile failed with exit code $LASTEXITCODE" }
}
elseif ($mingwClang) {
    Write-Host "==> Compiling quadrum_media.dll with LLVM-MinGW..."
    & $mingwClang.Source -O3 -std=c++17 -shared -DUNICODE -D_UNICODE $CppSrc -o $DllOut `
        -lmfplat -lmf -lmfuuid -ld3d11 -ldxgi -ldwmapi -lgdi32 -luser32 -lole32 -loleaut32 -lstrmiids -lwinmm -lmmdevapi -luuid `
        "-static-libgcc" "-static-libstdc++" "-Wl,-Bstatic" "-lwinpthread" "-Wl,-Bdynamic"
    if ($LASTEXITCODE -ne 0) { throw "LLVM-MinGW compile failed with exit code $LASTEXITCODE" }
}
else {
    throw "No C++ x64 compiler found (install Visual Studio Build Tools C++ workload or LLVM-MinGW)."
}

# Clean MSVC intermediate artifacts (.obj, .exp, .lib)
foreach ($ext in "*.obj", "*.exp", "*.lib") {
    Get-ChildItem -Path $OutDir -Filter $ext -ErrorAction SilentlyContinue | Remove-Item -Force
}

$item = Get-Item $DllOut
Write-Host "==> Built $($item.FullName) ($([math]::Round($item.Length / 1KB, 1)) KB)"
