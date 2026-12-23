# Packages Spoke-Quadrum into release\Spoke-Quadrum-<version>-win-x64.zip + SHA256SUMS (card 2623B).
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$name = "Spoke-Quadrum-$version-win-x64"

Write-Host "==> 1/3 Compiling native quadrum_media.dll..."
& (Join-Path $PSScriptRoot "native\build-native.ps1")

if (Test-Path release) { Remove-Item release -Recurse -Force }
$dir = Join-Path $PSScriptRoot "release\$name"

Write-Host "==> 2/3 Publishing Quadrum.exe (win-x64)..."
dotnet publish src\Quadrum\Quadrum.csproj -c Release -r win-x64 --self-contained true -o $dir -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "Publishing Quadrum failed." }

Get-ChildItem $dir -Filter *.pdb -Recurse | Remove-Item -Force
Copy-Item LICENSE, THIRD-PARTY-NOTICES.md, README.md, part.json $dir -Force
Copy-Item (Join-Path (Split-Path (Get-Command dotnet).Source) "ThirdPartyNotices.txt") "$dir\DOTNET-THIRD-PARTY-NOTICES.txt"

foreach ($need in 'Quadrum.exe', 'quadrum_media.dll', 'Interop.MSTSCLib.dll', 'AxInterop.MSTSCLib.dll', 'part.json', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'DOTNET-THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path (Join-Path $dir $need))) { throw "$need is missing from release staging folder." }
}

Write-Host "==> 3/3 Creating zip and SHA256SUMS..."
Compress-Archive -Path "$dir\*" -DestinationPath "release\$name.zip"
Remove-Item $dir -Recurse -Force

$sums = Get-ChildItem release -File | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)`n"
}
[IO.File]::WriteAllText("$PSScriptRoot\release\SHA256SUMS", -join $sums)
Get-ChildItem release
