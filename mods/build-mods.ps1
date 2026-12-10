# Builds the in-game MODs against your own copy of the game and copies them into the launcher.
# Usage: $env:STS2_REFERENCE_DIR = "C:\...\Slay the Spire 2\data_sts2_windows_x86_64"; .\mods\build-mods.ps1
$ErrorActionPreference = "Stop"
if (-not $env:STS2_REFERENCE_DIR) { throw "Set STS2_REFERENCE_DIR to the game's data_sts2_windows_x86_64 folder." }
dotnet build "$PSScriptRoot\Sts2LauncherLan\Sts2LauncherLan.csproj" -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$target = "$PSScriptRoot\..\src\Sts2Launcher.Core\BuiltinMods\sts2launcher_lan"
New-Item -ItemType Directory -Force $target | Out-Null
Copy-Item "$PSScriptRoot\Sts2LauncherLan\bin\Release\net9.0\sts2launcher_lan.dll", "$PSScriptRoot\Sts2LauncherLan\sts2launcher_lan.json" $target -Force
Write-Host "Copied to $target"
