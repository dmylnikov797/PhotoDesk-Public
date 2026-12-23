# Builds release\PhotoDesk-Setup-<version>.exe:
#   1. publishes PhotoDesk self-contained (no .NET needed on the target machine),
#   2. adds install-info.json with the release version,
#   3. zips it and appends the zip to the setup stub (PhotoDesk.Setup, .NET Framework 4.8).
# Local preview only.
param(
    [string]$OutDir = "$PSScriptRoot\..\release"
)
$ErrorActionPreference = "Stop"
$src = Resolve-Path "$PSScriptRoot\..\src"
$publish = Join-Path $env:TEMP ("photodesk-public-" + [Guid]::NewGuid().ToString("N"))
$version = ([xml](Get-Content "$src\PhotoDesk.App\PhotoDesk.App.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1


dotnet publish "$src\PhotoDesk.App" -c Release -r win-x64 --self-contained true -o $publish | Out-Host
if ($LASTEXITCODE) { throw "publish failed" }
dotnet build "$src\PhotoDesk.Setup" -c Release | Out-Host
if ($LASTEXITCODE) { throw "setup build failed" }

[IO.File]::WriteAllText("$publish\install-info.json", "{ `"version`": `"$version`" }")
Remove-Item "$publish\*.pdb" -ErrorAction SilentlyContinue

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = Resolve-Path $OutDir
$zip = "$publish.zip"

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

$setup = Join-Path $OutDir "PhotoDesk-Setup-$version.exe"
$out = [IO.File]::Create($setup)
foreach ($part in @("$src\PhotoDesk.Setup\bin\Release\net48\PhotoDesk.Setup.exe", $zip)) {
    $in = [IO.File]::OpenRead($part); $in.CopyTo($out); $in.Dispose()
}
$len = (Get-Item $zip).Length
$out.Write([BitConverter]::GetBytes([long]$len), 0, 8)
$out.Write([Text.Encoding]::ASCII.GetBytes("PDSETUP1"), 0, 8)
$out.Dispose()
Remove-Item $zip

$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
"{0}  {1:N1} MB  sha256 {2}" -f $setup, ((Get-Item $setup).Length / 1MB), $hash

