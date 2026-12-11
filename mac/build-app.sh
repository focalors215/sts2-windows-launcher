#!/usr/bin/env bash
# Builds the macOS app bundle and zips it into publish/.
# Usage: mac/build-app.sh [arm64|x64] [extra dotnet publish arguments]
# Default is the architecture of this machine. arm64 = Apple Silicon, x64 = Intel.
# The version comes from Directory.Build.props unless VERSION is set (the release workflow sets it from the tag).
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${1:-}"
if [ $# -gt 0 ]; then shift; fi
if [ -z "$arch" ]; then
    if [ "$(uname -m)" = "x86_64" ]; then arch=x64; else arch=arm64; fi
fi
case "$arch" in
    arm64 | x64) ;;
    *) echo "Unknown architecture: $arch (use arm64 or x64)" >&2; exit 2 ;;
esac

work="$root/publish/macos-$arch"
app="$work/杀戮尖塔2启动器.app"
zip="$root/publish/Sts2Launcher-macos-$arch.zip"
rm -rf "$work" "$zip"
mkdir -p "$app/Contents/MacOS"

version="${VERSION:-$(sed -n 's|.*<Version>\(.*\)</Version>.*|\1|p' "$root/Directory.Build.props")}"
dotnet publish "$root/src/Sts2Launcher.Mac" -c Release -r "osx-$arch" --self-contained true \
    -p:DebugType=none -p:DebugSymbols=false -p:Version="$version" -o "$app/Contents/MacOS" "$@"
sed "s|__VERSION__|$version|g" "$root/mac/Info.plist" > "$app/Contents/Info.plist"
chmod +x "$app/Contents/MacOS/Sts2Launcher"

if command -v codesign >/dev/null 2>&1; then
    # An ad-hoc signature (no developer certificate). Inner files first, then the bundle.
    find "$app/Contents/MacOS" -type f ! -name Sts2Launcher -exec codesign --force --sign - {} \;
    codesign --force --sign - "$app"
    codesign --verify --strict "$app"
    ditto -c -k --keepParent "$app" "$zip"
else
    # Not on a Mac: the .NET SDK has already signed the executable, which is enough to run it.
    chmod -R u+rwX,go+rX "$app"
    # Python's zipfile keeps Unix permissions and marks the Chinese file name as UTF-8; Linux "zip" does not.
    python3 -I - "$work" "$zip" <<'PY'
import os, sys, zipfile
work, target = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as archive:
    for folder, folders, files in os.walk(work):
        folders.sort()
        for name in folders + sorted(files):
            path = os.path.join(folder, name)
            archive.write(path, os.path.relpath(path, work))
PY
fi
echo "Built $app"
echo "Zipped to $zip"
