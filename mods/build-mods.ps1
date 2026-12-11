# Builds the in-game MODs against your own copy of the game and copies them into the launcher.
# Usage: $env:STS2_REFERENCE_DIR = "C:\...\Slay the Spire 2\data_sts2_windows_x86_64"; .\mods\build-mods.ps1
$ErrorActionPreference = "Stop"
if (-not $env:STS2_REFERENCE_DIR) { throw "Set STS2_REFERENCE_DIR to the game's data_sts2_windows_x86_64 folder." }
foreach ($pair in @(@("Sts2LauncherLan", "sts2launcher_lan"), @("Sts2LauncherTools", "sts2launcher_tools"), @("Sts2LauncherBigRoom", "sts2launcher_bigroom"))) {
    $project, $id = $pair
    dotnet build "$PSScriptRoot\$project\$project.csproj" -c Release @args
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $target = "$PSScriptRoot\..\src\Sts2Launcher.Core\BuiltinMods\$id"
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item "$PSScriptRoot\$project\bin\Release\net9.0\$id.dll", "$PSScriptRoot\$project\$id.json" $target -Force
    Write-Host "Copied $id to $target"
}
