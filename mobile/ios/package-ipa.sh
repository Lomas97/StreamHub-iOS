#!/usr/bin/env bash
set -euo pipefail

output="${1:?Expected an absolute path for StreamHub.ipa}"
if [[ "$output" != /* ]]; then
    echo "The IPA output path must be absolute." >&2
    exit 1
fi

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
source_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cp "$source_dir/project.yml" "$work/"
cp -R "$source_dir/StreamHub" "$work/"

xcodegen generate --spec "$work/project.yml" --project "$work"
xcodebuild \
    -project "$work/StreamHub.xcodeproj" \
    -scheme StreamHub \
    -configuration Release \
    -sdk iphoneos \
    -destination 'generic/platform=iOS' \
    -derivedDataPath "$work/build" \
    ARCHS=arm64 ONLY_ACTIVE_ARCH=NO \
    CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY= \
    build

app="$work/build/Build/Products/Release-iphoneos/StreamHub.app"
plist="$app/Info.plist"
executable="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$plist")"
binary="$app/$executable"
test "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleSupportedPlatforms:0' "$plist")" = iPhoneOS
test "$(xcrun lipo -archs "$binary")" = arm64
xcrun vtool -show-build "$binary" | grep -Eq '^[[:space:]]*platform[[:space:]]+IOS[[:space:]]*$'
test ! -e "$app/embedded.mobileprovision"
test ! -d "$app/_CodeSignature"
if codesign --display "$binary" >/dev/null 2>&1; then
    codesign --remove-signature "$binary"
fi
if codesign --display "$binary" >/dev/null 2>&1; then
    echo "The app executable is still signed." >&2
    exit 1
fi

mkdir -p "$work/Payload" "$(dirname "$output")"
ditto "$app" "$work/Payload/StreamHub.app"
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
printf 'Validated unsigned iPhoneOS arm64 IPA: %s\n' "$output"
