#!/usr/bin/env bash
# Builds the in-game MODs against your own copy of the game and copies them into the launcher.
# Usage: STS2_REFERENCE_DIR="/path/to/Slay the Spire 2/data_sts2_windows_x86_64" mods/build-mods.sh
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
: "${STS2_REFERENCE_DIR:?Set STS2_REFERENCE_DIR to the game data_sts2_windows_x86_64 folder}"
dotnet build "$here/Sts2LauncherLan/Sts2LauncherLan.csproj" -c Release "$@"
target="$here/../src/Sts2Launcher.Core/BuiltinMods/sts2launcher_lan"
mkdir -p "$target"
cp "$here/Sts2LauncherLan/bin/Release/net9.0/sts2launcher_lan.dll" "$here/Sts2LauncherLan/sts2launcher_lan.json" "$target/"
echo "Copied to $target"
