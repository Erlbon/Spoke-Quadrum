# Builds IronRDP's Remote Desktop control (MIT or Apache-2.0, Devolutions) into native\out\ironrdpax.dll (x64), with the
# licence texts of all that is in it. Does nothing when that control was built from the same commit, patch and script.
# Built here and not taken ready-made: the published control prints without Easy Print, and files printed on the far
# computer came out empty. native\ironrdp-easy-print.patch switches it on for all printers, and lets a printer ask for
# a file name without the far computer giving up and printing again. It also announces device redirection whenever sound
# is on: without it Windows never sends any sound.
# Needs Rust 1.94 or newer (MSVC), and Visual Studio's C++ tools with CMake and a Windows SDK.
$ErrorActionPreference = 'Stop'
$Commit = '446575d60e9784f7a66fb8a0abe0d8e7f60a967d'   # master on 28 December 2026
$Patch = Join-Path $PSScriptRoot 'ironrdp-easy-print.patch'
$OutDir = Join-Path $PSScriptRoot 'out'
$Source = Join-Path $PSScriptRoot 'ironrdp'
$TargetDir = Join-Path $PSScriptRoot 'obj'   # not in $Source: the C++ tools stop at paths over 260 characters
$Target = 'x86_64-pc-windows-msvc'

$stamp = Join-Path $OutDir 'ironrdpax.built-from'
$builtFrom = (Get-FileHash $PSCommandPath, $Patch).Hash -join ' '
if ((Test-Path "$OutDir\ironrdpax.dll") -and (Test-Path $stamp) -and (Get-Content $stamp) -eq $builtFrom) {
    Write-Host '==> ironrdpax.dll is up to date'
    return
}

if (-not (Test-Path (Join-Path $Source '.git'))) {
    git init --quiet $Source
    git -C $Source config core.longpaths true
    git -C $Source config core.autocrlf false
}
git -C $Source fetch --quiet --depth 1 https://github.com/Devolutions/IronRDP.git $Commit
if ($LASTEXITCODE -ne 0) { throw 'Could not fetch IronRDP.' }
git -C $Source checkout --quiet --force --detach $Commit
git -C $Source apply --ignore-whitespace $Patch
if ($LASTEXITCODE -ne 0) { throw 'The patch does not fit.' }

if (-not (Get-Command cmake.exe -ErrorAction SilentlyContinue)) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $cmake = & $vswhere -all -products * -find 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe' | Select-Object -First 1
    if (-not $cmake) { throw 'No CMake found (Visual Studio Build Tools, C++ workload).' }
    $env:PATH = "$(Split-Path $cmake);$env:PATH"
}

# The resource compiler finds winresrc.h only through INCLUDE.
$kits = Join-Path (Get-ItemPropertyValue 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots' KitsRoot10) 'Include'
$um = Get-Item "$kits\*\um\winresrc.h" | Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
if (-not $um) { throw 'No Windows SDK headers found (winresrc.h).' }
$env:INCLUDE = "$($um.DirectoryName);$(Join-Path $um.Directory.Parent.FullName 'shared');$env:INCLUDE"

# The same settings as IronRDP's own release: no Visual C++ runtime to install beside the control.
$env:RUSTFLAGS = '-C target-feature=+crt-static'
$env:AWS_LC_SYS_PREBUILT_NASM = '1'
$env:CMAKE_TOOLCHAIN_FILE = Join-Path $TargetDir 'opus-static-runtime.cmake'
New-Item -ItemType Directory -Force (Split-Path $env:CMAKE_TOOLCHAIN_FILE), $OutDir | Out-Null
Set-Content $env:CMAKE_TOOLCHAIN_FILE 'set(OPUS_STATIC_RUNTIME ON CACHE BOOL "Build Opus with the static MSVC runtime")'

$toolchain = (rustup show active-toolchain) -split ' ' | Select-Object -First 1   # not the one IronRDP's folder asks for
Push-Location $Source
try {
    cargo "+$toolchain" build --locked --release --target-dir $TargetDir --target $Target --package ironrdp-activex
    if ($LASTEXITCODE -ne 0) { throw "cargo failed with exit code $LASTEXITCODE" }

    # Each line: name, version and, for IronRDP's own, folder; licence; home page
    $packages = cargo "+$toolchain" tree --locked --offline --package ironrdp-activex --target $Target --edges normal --prefix none --format '{p}|{l}|{r}' |
        ForEach-Object { $_ -replace ' \(\*\)$' } | Sort-Object -Unique
    if ($LASTEXITCODE -ne 0) { throw 'Could not list the packages in IronRDP.' }
}
finally { Pop-Location }

# One entry for each different licence text, with the packages that carry it
$texts = [ordered]@{}
$cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME '.cargo' }
$list = foreach ($line in $packages) {
    $package, $licence, $page = $line -split '\|'
    $name, $version, $folder = $package -split ' ', 3
    $version = $version.TrimStart('v')
    "$name $version ($licence) $page"
    $files = if ($folder -like '(*crates*') { Get-ChildItem $Source -File }
    else { Get-ChildItem (Get-Item "$cargoHome\registry\src\*\$name-$version").FullName -File -Recurse -Depth 3 }
    foreach ($file in $files | Where-Object Name -Match '^(un)?licen[sc]e|^copying|^notice|^copyright') {
        $text = ([IO.File]::ReadAllText($file.FullName) -replace "`r`n", "`n").Trim()
        if (-not $texts.Contains($text)) { $texts[$text] = [Collections.Generic.List[string]]::new() }
        if (-not $texts[$text].Contains($name)) { $texts[$text].Add($name) }
    }
}
$notices = @("ironrdpax.dll is IronRDP's Remote Desktop control, commit $Commit, with the change in ironrdp-easy-print.patch.",
    'These packages are in it, and the Rust standard library (MIT or Apache-2.0, https://github.com/rust-lang/rust):', '') + $list
foreach ($text in $texts.Keys) { $notices += '', ('=' * 100), "For: $($texts[$text] -join ', ')", '', $text }
[IO.File]::WriteAllText("$OutDir\IRONRDP-THIRD-PARTY-NOTICES.txt", ($notices -join "`n") + "`n")

Copy-Item "$TargetDir\$Target\release\ironrdpax.dll" $OutDir -Force
Set-Content $stamp $builtFrom
Write-Host "==> Built ironrdpax.dll ($([math]::Round((Get-Item "$OutDir\ironrdpax.dll").Length / 1MB, 1)) MB), $(@($packages).Count) packages, $($texts.Count) licence texts"
