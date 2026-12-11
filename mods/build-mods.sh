#!/usr/bin/env bash
# Builds the in-game MODs against your own copy of the game and copies them into the launcher.
# Usage: STS2_REFERENCE_DIR="/path/to/Slay the Spire 2/data_sts2_windows_x86_64" mods/build-mods.sh [extra dotnet build args]
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
: "${STS2_REFERENCE_DIR:?Set STS2_REFERENCE_DIR to the game data_sts2_windows_x86_64 folder}"
for pair in "Sts2LauncherLan:sts2launcher_lan" "Sts2LauncherTools:sts2launcher_tools" "Sts2LauncherBigRoom:sts2launcher_bigroom"; do
  project="${pair%%:*}"; id="${pair##*:}"
  dotnet build "$here/$project/$project.csproj" -c Release "$@"
  target="$here/../src/Sts2Launcher.Core/BuiltinMods/$id"
  mkdir -p "$target"
  cp "$here/$project/bin/Release/net9.0/$id.dll" "$here/$project/$id.json" "$target/"
  echo "Copied $id to $target"
done
