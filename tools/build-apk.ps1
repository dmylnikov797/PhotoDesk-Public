# Builds the Android app (PhotoDesk.Mobile) into a single installable APK.
# Uses a user-local .NET 10 SDK with the maui-android workload (%LOCALAPPDATA%\dotnet-mobile), the Android SDK in
# %LOCALAPPDATA%\Android\Sdk and JDK 17. The APK is signed with a key kept outside the repository (-KeyStore).
param(
    [string]$DotnetRoot = "$env:LOCALAPPDATA\dotnet-mobile",
    [string]$AndroidSdk = "$env:LOCALAPPDATA\Android\Sdk",
    [string]$Configuration = "Release",
    [string]$OutDir = "$PSScriptRoot\..\release",
    [string]$KeyStore = "",
    [string]$KeyAlias = ""
)
$ErrorActionPreference = "Stop"
$env:DOTNET_ROOT = $DotnetRoot
$env:DOTNET_MULTILEVEL_LOOKUP = "0"
$dotnet = Join-Path $env:DOTNET_ROOT "dotnet.exe"
$jdk = (Get-ChildItem "C:\Program Files\Eclipse Adoptium" -Directory | Where-Object Name -like "jdk-17*" | Select-Object -First 1).FullName
$project = Join-Path $PSScriptRoot "..\src\PhotoDesk.Mobile\PhotoDesk.Mobile.csproj"

$sign = @()
if ($Configuration -eq "Release") {
    if (!$KeyAlias -or !$KeyStore -or !(Test-Path -LiteralPath $KeyStore -PathType Leaf) -or !$env:PHOTODESK_PUBLIC_KEY_PASS) {
        throw "Specify -KeyStore and -KeyAlias and set PHOTODESK_PUBLIC_KEY_PASS outside the project."
    }
    $sign = @("-p:AndroidKeyStore=true", "-p:AndroidSigningKeyStore=$KeyStore", "-p:AndroidSigningKeyAlias=$KeyAlias",
              "-p:AndroidSigningKeyPass=env:PHOTODESK_PUBLIC_KEY_PASS", "-p:AndroidSigningStorePass=env:PHOTODESK_PUBLIC_KEY_PASS")
}

& $dotnet publish $project -c $Configuration -f net10.0-android `
    -p:UseDefaultPublishRuntimeIdentifier=false `
    -p:AndroidSdkDirectory="$AndroidSdk" -p:JavaSdkDirectory="$jdk" @sign
if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась" }

[xml]$proj = Get-Content $project
$version = $proj.Project.PropertyGroup.ApplicationDisplayVersion | Where-Object { $_ } | Select-Object -First 1
$applicationId = $proj.Project.PropertyGroup.ApplicationId | Where-Object { $_ } | Select-Object -First 1
$publishDir = Join-Path (Split-Path $project) "bin\$Configuration\net10.0-android\publish"
$apk = Get-Item -LiteralPath (Join-Path $publishDir "$applicationId-Signed.apk")
New-Item -ItemType Directory -Force $OutDir | Out-Null
$target = Join-Path $OutDir "PhotoDesk-Android-$version.apk"
Copy-Item $apk.FullName $target -Force
$hash = (Get-FileHash $target -Algorithm SHA256).Hash
"{0}  {1:N1} MB  sha256 {2}" -f $target, ((Get-Item $target).Length / 1MB), $hash
