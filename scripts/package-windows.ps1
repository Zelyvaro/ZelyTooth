# Construit l'installeur Windows de ZelyTooth (APK du téléphone + ADB inclus, runtime .NET inclus).
#   powershell -File scripts/package-windows.ps1
# Sortie : artifacts/ZelyTooth-Windows-x64-Setup.exe
param([string] $Iscc = "")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$art = Join-Path $root "artifacts"
$pub = Join-Path $art "publish"
$payload = Join-Path $root "dist/payload"

# Version unique : Directory.Build.props.
$Version = ([xml](Get-Content (Join-Path $root "Directory.Build.props") -Raw)).Project.PropertyGroup.Version

# 1. APK (appli du téléphone + service lancé par ADB), signé avec la clé de signing/.
$env:JAVA_HOME = Join-Path $env:USERPROFILE "dev-tools/jdk17"
$android = Join-Path $root "apps/android"
& (Join-Path $android "gradlew.bat") -p $android assembleRelease --console=plain -q --no-daemon
if ($LASTEXITCODE -ne 0) { throw "Compilation Android échouée" }
New-Item -ItemType Directory -Force (Join-Path $payload "adb") | Out-Null
Copy-Item (Join-Path $android "app/build/outputs/apk/release/app-release.apk") (Join-Path $payload "zelytooth.apk") -Force

# 2. ADB (platform-tools de ce poste).
$pt = Join-Path $env:USERPROFILE "platform-tools"
foreach ($f in "adb.exe", "AdbWinApi.dll", "AdbWinUsbApi.dll") { Copy-Item (Join-Path $pt $f) (Join-Path $payload "adb") -Force }

# 3. Application autonome.
if (Test-Path $art) { Remove-Item $art -Recurse -Force }
New-Item -ItemType Directory -Force $pub | Out-Null
dotnet publish (Join-Path $root "apps/windows/ZelyTooth/ZelyTooth.csproj") -c Release -r win-x64 --self-contained true `
    -p:DebugType=none -o $pub -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish a échoué" }

# 4. Installeur.
if (-not $Iscc) {
    $Iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw "Inno Setup (ISCC.exe) introuvable" }
& $Iscc /Q "/DAppVersion=$Version" "/DSourceDir=$pub" "/DOutputDir=$art" (Join-Path $root "packaging/windows/ZelyTooth.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup a échoué" }

Get-ChildItem $art -File | ForEach-Object { "{0}  {1:N1} Mo" -f $_.Name, ($_.Length / 1MB) }
