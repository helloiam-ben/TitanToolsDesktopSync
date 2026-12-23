#!/usr/bin/env bash
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
architecture="$(uname -m)"
case "$architecture" in
    arm64) rid=osx-arm64 ;;
    x86_64) rid=osx-x64 ;;
    *) printf 'Unsupported Mac build architecture: %s\n' "$architecture" >&2; exit 1 ;;
esac
output="${1:-$here/dist}"
mkdir -p "$output"
output="$(cd "$output" && pwd)"
stage="$(mktemp -d)"
trap 'rm -rf "$stage"' EXIT
app="$stage/TitanTools Desktop Sync.app"
destination="$output/TitanToolsDesktopSync-macOS-$architecture.zip"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$stage/TitanHelmet.iconset"

export MACOSX_DEPLOYMENT_TARGET=14.0 DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet publish "$here/Export/TitanToolsExport.csproj" --configuration Release \
    --runtime "$rid" --self-contained true --output "$stage/exporter"
install -m 755 "$stage/exporter/TitanToolsExport" "$app/Contents/MacOS/TitanToolsExport"
xcrun swiftc -swift-version 5 -parse-as-library -O -target "$architecture-apple-macosx14.0" \
    "$here/App.swift" "$here/MainView.swift" "$here/Sync.swift" "$here/SyncChecks.swift" \
    -o "$app/Contents/MacOS/TitanToolsDesktopSync"
cp "$here/Info.plist" "$app/Contents/Info.plist"
cp "$here/TitanHelmet.png" "$app/Contents/Resources/TitanHelmet.png"
for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$here/TitanHelmet.png" --out "$stage/TitanHelmet.iconset/icon_${size}x${size}.png" >/dev/null
    double=$((size * 2))
    sips -z "$double" "$double" "$here/TitanHelmet.png" --out "$stage/TitanHelmet.iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$stage/TitanHelmet.iconset" -o "$app/Contents/Resources/TitanHelmet.icns"
plutil -lint "$app/Contents/Info.plist"
identity="${TITAN_DEVELOPER_ID:--}"
codesign --force --options runtime --sign "$identity" "$app/Contents/MacOS/TitanToolsExport"
codesign --force --options runtime --sign "$identity" "$app"
codesign --verify --deep --strict --verbose=2 "$app"
bash "$here/smoke.sh" "$app"

if [[ -n "${TITAN_DEVELOPER_ID:-}" ]]; then
    : "${TITAN_NOTARY_PROFILE:?Set a notarytool keychain profile before distributing the Developer ID build}"
    ditto -c -k --keepParent "$app" "$stage/to-notarize.zip"
    xcrun notarytool submit "$stage/to-notarize.zip" --keychain-profile "$TITAN_NOTARY_PROFILE" --wait
    xcrun stapler staple "$app"
    xcrun stapler validate "$app"
    spctl --assess --type execute --verbose "$app"
fi
ditto -c -k --keepParent "$app" "$destination"
(cd "$output" && shasum -a 256 "$(basename "$destination")" > "$(basename "$destination").sha256")
printf 'Wrote %s and its SHA-256 checksum\n' "$destination"
