#!/bin/bash
# Copyright (c) 2026 Neil Colvin. See LICENSE.
# Operate on a new private copy only. No notarization unless explicitly requested.
set -euo pipefail
umask 077
export PATH=/usr/bin:/bin:/usr/sbin:/sbin
case "${1:-}" in
  --prerelease) test "$#" = 3 || exit 2; signer=-; mode=prerelease ;;
  --test) test "$#" = 3 || exit 2; signer=-; mode=test ;;
  --release) test "$#" = 5 || exit 2; signer=$4; profile=$5; mode=release
    [[ "$signer" =~ ^[a-fA-F0-9]{40}$ && -n "$profile" ]] || exit 2
    security find-identity -v -p codesigning | grep -Fi "$signer" | grep 'Developer ID Application:' >/dev/null ;;
  *) echo "Use --prerelease or --test INPUT.tar.gz SHA256 or --release INPUT.tar.gz SHA256 CERT_HASH NOTARY_PROFILE" >&2; exit 2 ;;
esac
archive=$2
[[ -f "$archive" && "$3" =~ ^[a-fA-F0-9]{64}$ ]] || exit 2
test "$(shasum -a 256 "$archive" | cut -d ' ' -f1)" = "$(echo "$3" | tr A-F a-f)"
case "$(basename "$archive")" in
 TouchpanelDirect-1.0.0-osx-arm64-unsigned.tar.gz) arch=arm64; rid=osx-arm64 ;;
 TouchpanelDirect-1.0.0-osx-x64-unsigned.tar.gz) arch=x86_64; rid=osx-x64 ;;
 *) exit 2 ;;
esac
scratch=$(mktemp -d "$PWD/td-$rid.XXXXXXXX")
echo "Working directory $scratch"
mkdir "$scratch/Touchpanel Direct"
kit="$scratch/Touchpanel Direct"
tar -xzf "$archive" -C "$kit"
app="$kit/Touchpanel Direct.app"
exe="$app/Contents/MacOS/TouchpanelDirect"
plutil -insert NSLocalNetworkUsageDescription -string 'Touchpanel Direct connects to the Crestron Home processor and panels you select to read their status and apply changes you confirm.' "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist"
test "$(plutil -extract CFBundleIdentifier raw "$app/Contents/Info.plist")" = com.oznetmaster.touchpaneldirect
test "$(plutil -extract CFBundleVersion raw "$app/Contents/Info.plist")" = 1.0.0
test "$(lipo -archs "$exe")" = "$arch"
test -f "$kit/docs/Handbook.html"
test -f "$kit/Notices/DevTools-LICENSE.txt"
cmp "$kit/TouchpanelDirect.pkg" "$app/Contents/MacOS/TouchpanelDirect.pkg"
test "$(shasum -a 256 "$kit/TouchpanelDirect.pkg" | cut -d ' ' -f1)" = 6a44a58297c43352d93319f1df20b7727744d50f8ee27998e637b14a7d9027b2
cat > "$scratch/entitlements.plist" <<'EOF'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict><key>com.apple.security.cs.allow-jit</key><true/></dict></plist>
EOF
# Keep managed assemblies and data in the sealed resource directory. The .NET
# host opens these next to the executable through relative in-bundle links.
mkdir "$app/Contents/Resources/runtime"
for resource in "$app"/Contents/MacOS/*; do
  name=$(basename "$resource")
  case "$name" in
    TouchpanelDirect) continue ;;
    createdump|*.dylib) ln -s "../../MacOS/$name" "$app/Contents/Resources/runtime/$name" ;;
    *.dll|*.json|Setup.html|TouchpanelDirect.pkg)
      mv "$resource" "$app/Contents/Resources/runtime/$name"
      if [[ "$name" = TouchpanelDirect.dll ]]; then ln -s "../Resources/runtime/$name" "$resource"; fi ;;
    *) exit 2 ;;
  esac
done
flags=(--force --sign "$signer")
if [[ "$mode" = release ]]; then
  flags+=(--options runtime --timestamp)
else
  # Ad hoc signatures have no Team ID. Only a Developer ID build can test
  # hardened runtime library validation with a common Team ID.
  flags+=(--timestamp=none)
fi
for binary in "$app"/Contents/MacOS/*.dylib "$app/Contents/MacOS/createdump"; do
  test "$(lipo -archs "$binary")" = "$arch"
  codesign "${flags[@]}" "$binary"
done
codesign "${flags[@]}" --entitlements "$scratch/entitlements.plist" "$app"
codesign --verify --strict --deep --verbose=2 "$app"
if [[ "$mode" = release ]]; then
  codesign -dv --verbose=4 "$app" 2>&1 | grep '^Authority=Developer ID Application:'
  ditto -c -k --keepParent "$app" "$scratch/submit.zip"
  xcrun notarytool submit "$scratch/submit.zip" --keychain-profile "$profile" --wait --output-format plist > "$scratch/result.plist"
  test "$(plutil -extract status raw "$scratch/result.plist")" = Accepted
  xcrun stapler staple "$app"
  xcrun stapler validate "$app"
  spctl --assess --type execute --verbose "$app"
  suffix=''
else
  suffix='-local-test'
fi
(
  cd "$kit"
  find . -type f ! -name SHA256SUMS.txt | LC_ALL=C sort | while read -r f; do shasum -a 256 "$f"; done > SHA256SUMS.txt
)
out="$scratch/TouchpanelDirect-1.0.0-$rid$suffix.zip"
if [[ "$mode" = prerelease ]]; then
  grep -Fq '1.0.0-rc.1' "$kit/docs/GettingStarted.md"
  grep -Fq '1.0.0-rc.1' "$app/Contents/Resources/runtime/Setup.html"
  out="$scratch/TouchpanelDirect-1.0.0-rc.1-$rid-adhoc.zip"
fi
ditto -c -k --keepParent "$kit" "$out"
ditto -x -k "$out" "$scratch/check"
cd "$scratch/check/Touchpanel Direct"
shasum -a 256 -c SHA256SUMS.txt >/dev/null
codesign --verify --strict --deep 'Touchpanel Direct.app'
cmp TouchpanelDirect.pkg 'Touchpanel Direct.app/Contents/Resources/runtime/TouchpanelDirect.pkg'
test -s 'Touchpanel Direct.app/Contents/Resources/runtime/Setup.html'
if [[ "$mode" = release ]]; then
  xcrun stapler validate 'Touchpanel Direct.app'
  spctl --assess --type execute 'Touchpanel Direct.app'
fi
if [[ "$(uname -m)" = "$arch" ]]; then
  'Touchpanel Direct.app/Contents/MacOS/TouchpanelDirect' --verify-devtools | grep 'Version=1.37.0.0'
fi
cd "$scratch"
shasum -a 256 "$(basename "$out")" > SHA256SUMS.txt
cat SHA256SUMS.txt
echo "PASS $rid $mode"
