#!/bin/bash
# Archives the iPhone and iPad app and sends it to TestFlight. Nothing is submitted to the App Store.
# Steps and where the values come from: engineering/validation/native-apple-testflight-2026-11.md
#
#   release/testflight.sh                 archive, sign and upload
#   release/testflight.sh --archive-only  archive and sign, do not upload
#   release/testflight.sh --check         unsigned Release archive; needs no Apple account
#
# Signing values come from the environment and are never written to the repository:
#   TUVIMA_APPLE_TEAM_ID, TUVIMA_ASC_KEY_ID, TUVIMA_ASC_ISSUER_ID, TUVIMA_ASC_KEY_FILE (path to the .p8 file),
#   TUVIMA_BUILD_NUMBER (raise it for every upload). TUVIMA_CARPLAY=1 once Apple has granted CarPlay.
set -euo pipefail

mode="${1:-upload}"
case "$mode" in
  upload|--archive-only|--check) ;;
  *) echo "Unknown option: $mode (use --archive-only or --check)" >&2; exit 2 ;;
esac

apple="$(cd "$(dirname "$0")/.." && pwd)"
cd "$apple"
# Under build/: ignored by Git and by the checks that read source files.
out="$apple/build/release"
archive="$out/Library.xcarchive"

need() {
  if [ -z "${!1:-}" ]; then echo "Set $1 first (see the TestFlight checklist)." >&2; exit 2; fi
}

command -v xcodegen >/dev/null || { echo "Install XcodeGen first: brew install xcodegen" >&2; exit 2; }

if [ "$mode" != "--check" ]; then
  for name in TUVIMA_APPLE_TEAM_ID TUVIMA_ASC_KEY_ID TUVIMA_ASC_ISSUER_ID TUVIMA_ASC_KEY_FILE TUVIMA_BUILD_NUMBER; do
    need "$name"
  done
  [ -f "$TUVIMA_ASC_KEY_FILE" ] || { echo "No key file at TUVIMA_ASC_KEY_FILE." >&2; exit 2; }
  [[ "$TUVIMA_APPLE_TEAM_ID" =~ ^[A-Z0-9]{10}$ ]] || { echo "TUVIMA_APPLE_TEAM_ID is 10 letters and digits." >&2; exit 2; }
  case "$TUVIMA_BUILD_NUMBER" in ''|*[!0-9]*) echo "TUVIMA_BUILD_NUMBER must be a number." >&2; exit 2 ;; esac
fi

xcodegen generate >/dev/null
rm -rf "$archive" "$out/export"
mkdir -p "$out"

entitlements="release/Distribution.entitlements"
if [ "${TUVIMA_CARPLAY:-0}" = "1" ]; then entitlements="iOS/Tuvima.entitlements"; fi

args=(-project TuvimaApple.xcodeproj -scheme Tuvima -configuration Release
      -destination 'generic/platform=iOS' -archivePath "$archive" -derivedDataPath "$out/derived"
      "TUVIMA_ENTITLEMENTS=$entitlements" "CURRENT_PROJECT_VERSION=${TUVIMA_BUILD_NUMBER:-1}")

if [ "$mode" = "--check" ]; then
  xcodebuild "${args[@]}" CODE_SIGNING_ALLOWED=NO archive
  echo "Unsigned Release archive made at $archive"
  exit 0
fi

auth=(-allowProvisioningUpdates -authenticationKeyPath "$TUVIMA_ASC_KEY_FILE"
      -authenticationKeyID "$TUVIMA_ASC_KEY_ID" -authenticationKeyIssuerID "$TUVIMA_ASC_ISSUER_ID")

xcodebuild "${args[@]}" "${auth[@]}" "DEVELOPMENT_TEAM=$TUVIMA_APPLE_TEAM_ID" CODE_SIGN_STYLE=Automatic archive

destination="upload"
if [ "$mode" = "--archive-only" ]; then destination="export"; fi
options="$out/ExportOptions.plist"
cat > "$options" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>method</key><string>app-store-connect</string>
  <key>destination</key><string>$destination</string>
  <key>teamID</key><string>$TUVIMA_APPLE_TEAM_ID</string>
  <key>signingStyle</key><string>automatic</string>
  <key>manageAppVersionAndBuildNumber</key><false/>
</dict></plist>
PLIST

xcodebuild -exportArchive -archivePath "$archive" -exportPath "$out/export" -exportOptionsPlist "$options" "${auth[@]}"
if [ "$destination" = "upload" ]; then
  echo "Sent to App Store Connect. It appears under TestFlight after processing."
else
  echo "Signed build written to $out/export"
fi
