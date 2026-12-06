#!/usr/bin/env bash
# Builds Foundries & Frontiers and packages it as an installable Vintage Story mod zip.
set -e
export PATH="$HOME/.dotnet:/home/claude/.dotnet:$PATH"
cd "$(dirname "$0")"

VERSION=$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' modinfo.json | head -1)
[ -n "$VERSION" ] || { echo "no version in modinfo.json" >&2; exit 1; }
OUT="dist"
STAGE="$OUT/stage"

rm -rf "$STAGE" && mkdir -p "$STAGE"
dotnet build -c Release -v quiet --nologo

cp bin/Release/FoundriesFrontiers.dll "$STAGE/"
cp modinfo.json "$STAGE/"
cp -r assets "$STAGE/"

ZIP="$OUT/foundriesfrontiers_${VERSION}.zip"
rm -f "$ZIP"
if command -v zip >/dev/null 2>&1; then
  (cd "$STAGE" && zip -qr "../foundriesfrontiers_${VERSION}.zip" .)
else
  # No zip on a stock Windows Git Bash. The bsdtar Windows ships writes a real zip.
  (cd "$STAGE" && /c/Windows/System32/tar.exe -a -cf "../foundriesfrontiers_${VERSION}.zip" *)
fi

echo "packaged: $ZIP  ($(du -h "$ZIP" | cut -f1))"
unzip -l "$ZIP"
