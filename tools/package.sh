#!/usr/bin/env bash
# Developer packaging script (players do not need this - they just use the zips in release/).
# Usage: tools/package.sh [path-to-extracted-BepInEx_win_x64]
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION=$(grep -oP '(?<=<Version>)[^<]+' src/VRoidZeepkist.csproj)
dotnet build src/VRoidZeepkist.csproj -c Release
STAGE=$(mktemp -d)
mkdir -p "$STAGE/BepInEx/plugins/VRoidZeepkist" "$STAGE/VRoidZeepkist/Avatars" "$STAGE/VRoidZeepkist/Animations" "$STAGE/VRoidZeepkist/AvatarConfigs" "$STAGE/VRoidZeepkist/Footsteps"
cp src/bin/Release/VRoidZeepkist.dll "$STAGE/BepInEx/plugins/VRoidZeepkist/"
cp LICENSE "$STAGE/BepInEx/plugins/VRoidZeepkist/LICENSE.txt"
cp package/README.txt "$STAGE/VRoidZeepkist-README.txt"
cp package/Avatars-README.txt "$STAGE/VRoidZeepkist/Avatars/README.txt"
cp package/Animations-README.txt "$STAGE/VRoidZeepkist/Animations/README.txt"
cp package/Footsteps-README.txt "$STAGE/VRoidZeepkist/Footsteps/README.txt"
mkdir -p release
rm -f release/VRoidZeepkist-*.zip
(cd "$STAGE" && zip -qr -X "$OLDPWD/release/VRoidZeepkist-$VERSION.zip" .)
if [ $# -ge 1 ]; then
  cp -r "$1"/. "$STAGE/"
  cp package/BepInEx-NOTICE.txt "$STAGE/BepInEx/BepInEx-NOTICE.txt"
  (cd "$STAGE" && zip -qr -X "$OLDPWD/release/VRoidZeepkist-$VERSION-with-BepInEx.zip" .)
fi
rm -rf "$STAGE"
ls -la release
