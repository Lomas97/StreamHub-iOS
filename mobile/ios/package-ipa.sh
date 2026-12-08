#!/usr/bin/env bash
set -euo pipefail

output_dir="${1:?Expected an absolute output directory for the IPAs}"
if [[ "$output_dir" != /* ]]; then
    echo "The IPA output directory must be absolute." >&2
    exit 1
fi

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
edition="${STREAMHUB_IOS_EDITION:-personal}"
case "$edition" in
    friends) edition_flags=(-p:FriendsEdition=true) ;;
    personal) edition_flags=(-p:FriendsEdition=false) ;;
    *) echo "Edición iOS no reconocida." >&2; exit 1 ;;
esac
if [[ -n "${STREAMHUB_RELEASE_VERSION:-}" || -n "${STREAMHUB_RELEASE_BUILD:-}" ]]; then
    [[ "${STREAMHUB_RELEASE_VERSION:-}" =~ ^[0-9]+\.[0-9]+(\.[0-9]+)?$ ]]
    [[ "${STREAMHUB_RELEASE_BUILD:-}" =~ ^[1-9][0-9]*$ ]]
    edition_flags+=("-p:ApplicationDisplayVersion=$STREAMHUB_RELEASE_VERSION" "-p:ApplicationVersion=$STREAMHUB_RELEASE_BUILD")
fi
dotnet build "$repo/StreamHub.iOS/StreamHub.iOS.csproj" \
    -c Release -f net10.0-ios -r ios-arm64 \
    -p:EnableCodeSigning=false -p:CodesignRequireProvisioningProfile=false -p:BuildIpa=false "${edition_flags[@]}"

mkdir -p "$work/Payload" "$output_dir"
app="$work/Payload/StreamHub.app"
ditto "$repo/StreamHub.iOS/bin/Release/net10.0-ios/ios-arm64/StreamHub.app" "$app"
plist="$app/Info.plist"
plutil -lint "$plist"
executable="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$plist")"
binary="$app/$executable"
test "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleSupportedPlatforms:0' "$plist")" = iPhoneOS
test "$(xcrun lipo -archs "$binary")" = arm64
xcrun vtool -show-build "$binary" | grep -Eq '^[[:space:]]*platform[[:space:]]+IOS[[:space:]]*$'
test ! -e "$app/embedded.mobileprovision"
test ! -d "$app/_CodeSignature"
test -n "$(find "$app" -name StreamHub.Mobile.dll -print)"
test -n "$(find "$app" -name Microsoft.AspNetCore.Components.WebView.Maui.dll -print)"
test -n "$(find "$app" -path '*/wwwroot/index.html' -print)"
test -n "$(find "$app" -name mobile.css -print)"

package() {
    local output="$1"
    python3 - "$work" "$output" <<'PY'
import pathlib
import sys
import zipfile

work = pathlib.Path(sys.argv[1])
with zipfile.ZipFile(sys.argv[2], "w", compression=zipfile.ZIP_DEFLATED) as ipa:
    for entry in sorted((work / "Payload").rglob("*")):
        # Some Sideloadly versions hash the raw ZIP entry while signing Info.plist.
        method = zipfile.ZIP_STORED if entry.name == "Info.plist" else None
        ipa.write(entry, entry.relative_to(work).as_posix(), compress_type=method)
    assert ipa.getinfo("Payload/StreamHub.app/Info.plist").compress_type == zipfile.ZIP_STORED
PY
    unzip -tq "$output"
    unzip -p "$output" 'Payload/StreamHub.app/Info.plist' >/dev/null
    unzip -p "$output" "Payload/StreamHub.app/$executable" >/dev/null
}

# Start both variants with the same unsigned executable.
if codesign --display "$binary" >/dev/null 2>&1; then
    codesign --remove-signature "$binary"
fi
load_commands="$(xcrun otool -l "$binary")"
if codesign --display "$binary" >/dev/null 2>&1 ||
    grep -Eq '^[[:space:]]*cmd LC_CODE_SIGNATURE$' <<< "$load_commands"; then
    echo "Unexpected code signature in the unsigned executable." >&2
    exit 1
fi
package "$output_dir/StreamHub.ipa"
if [[ -n "${STREAMHUB_RELEASE_VERSION:-}" ]]; then
    python3 "$repo/mobile/ios/release-metadata.py" "$output_dir/StreamHub.ipa" "$edition" \
        "$STREAMHUB_RELEASE_VERSION" "$STREAMHUB_RELEASE_BUILD" \
        "${STREAMHUB_MINIMUM_VERSION:?}" "${STREAMHUB_RELEASE_NOTES:?}"
fi

codesign --force --sign - --timestamp=none "$app"
codesign --verify --strict --deep --verbose=2 "$app"
signature_info="$(codesign --display --verbose=4 "$app" 2>&1)"
load_commands="$(xcrun otool -l "$binary")"
grep -Fx 'Signature=adhoc' <<< "$signature_info"
grep -E '^[[:space:]]*cmd LC_CODE_SIGNATURE$' <<< "$load_commands"
plutil -lint "$plist" "$app/_CodeSignature/CodeResources"
test ! -e "$app/embedded.mobileprovision"
package "$output_dir/StreamHub-AdHoc.ipa"

mkdir "$work/checked"
ditto -x -k "$output_dir/StreamHub-AdHoc.ipa" "$work/checked"
codesign --verify --strict --deep --verbose=2 "$work/checked/Payload/StreamHub.app"
printf 'Validated both iPhoneOS arm64 IPAs in %s\n' "$output_dir"
