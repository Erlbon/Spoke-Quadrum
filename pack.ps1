# Packages Spoke-Quadrum into release\Spoke-Quadrum-<version>-win-x64.zip, which has .NET in it, and
# Spoke-Quadrum-<version>-win-x64-net10.zip, for Roda, which gives its Spokes one .NET 10 to share; + SHA256SUMS (card 2623B).
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$name = "Spoke-Quadrum-$version-win-x64"

Write-Host "==> 1/3 Compiling native quadrum_media.dll and ironrdpax.dll..."
& (Join-Path $PSScriptRoot "native\build-native.ps1")
& (Join-Path $PSScriptRoot "native\build-ironrdp.ps1")

if (Test-Path release) { Remove-Item release -Recurse -Force }

foreach ($withDotNet in $true, $false) {
    $zip = if ($withDotNet) { $name } else { "$name-net10" }
    $dir = Join-Path $PSScriptRoot "release\$zip"

    Write-Host "==> 2/3 Publishing Quadrum.exe for $zip..."
    dotnet publish src\Quadrum\Quadrum.csproj -c Release -r win-x64 --self-contained $withDotNet.ToString().ToLowerInvariant() -o $dir -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw "Publishing Quadrum failed." }

    Get-ChildItem $dir -Filter *.pdb -Recurse | Remove-Item -Force
    Copy-Item LICENSE, THIRD-PARTY-NOTICES.md, README.md, part.json $dir -Force
    if ($withDotNet) { Copy-Item (Join-Path (Split-Path (Get-Command dotnet).Source) "ThirdPartyNotices.txt") "$dir\DOTNET-THIRD-PARTY-NOTICES.txt" }

    $needed = 'Quadrum.exe', 'quadrum_media.dll', 'ironrdpax.dll', 'IRONRDP-THIRD-PARTY-NOTICES.txt', 'Interop.MSTSCLib.dll', 'AxInterop.MSTSCLib.dll', 'part.json', 'LICENSE', 'THIRD-PARTY-NOTICES.md'
    if ($withDotNet) { $needed += 'DOTNET-THIRD-PARTY-NOTICES.txt', 'coreclr.dll' }
    foreach ($need in $needed) {
        if (-not (Test-Path (Join-Path $dir $need))) { throw "$need is missing from release staging folder." }
    }

    Write-Host "==> 3/3 Creating $zip.zip..."
    Compress-Archive -Path "$dir\*" -DestinationPath "release\$zip.zip"
    Remove-Item $dir -Recurse -Force
}

$sums = Get-ChildItem release -File | ForEach-Object {
    "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)`n"
}
[IO.File]::WriteAllText("$PSScriptRoot\release\SHA256SUMS", -join $sums)
Get-ChildItem release
