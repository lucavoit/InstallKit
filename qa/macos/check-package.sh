#!/usr/bin/env bash
# Installs the HelloDesktop sample from its .pkg, opens a file with it, and adds its optional feature. Used by CI on an Apple Silicon Mac.
#
#   qa/macos/check-package.sh path/to/folder [folder for a screenshot]
set -euo pipefail
folder=$(cd "$1" && pwd)
shots=${2:-}
app="/Applications/Hello Desktop.app"
id=com.contoso.HelloDesktop
feature="/Library/Application Support/$id"
work=$(mktemp -d)
fail() { echo "FAILED: $*" >&2; exit 1; }
[ ! -e "$app" ] || fail "$app is already installed"
cleanup() {
  pkill -x HelloDesktop || true
  sudo rm -rf "$app" "$feature"
  for receipt in $(pkgutil --pkgs | grep "^$id" || true); do sudo pkgutil --forget "$receipt" >/dev/null; done
  rm -rf "$work"
}
trap cleanup EXIT

pkg=$(ls "$folder"/hello-desktop-*-arm64.pkg)
# The value of a setting of the feature's checkbox.
checked() { installer -showChoicesXML -pkg "$pkg" -target / > "$work/choices.plist"; plutil -convert json -o - "$work/choices.plist" | python3 -c "
import json, sys
def walk(items):
    for i in items:
        yield i
        yield from walk(i.get('childItems', []))
print([i['choiceIsSelected'] for i in walk(json.load(sys.stdin)) if i['choiceIdentifier'] == '$id.feature.Examples'][0])"; }
verify() { codesign --verify --deep --strict --verbose=2 "$app" || fail "the signature of the installed app is broken"; }

[ "$(checked)" = 0 ] || fail "the feature is ticked although it is off by default"
sudo installer -pkg "$pkg" -target /
[ -d "$app" ] || fail "the app is not in /Applications"
[ ! -e "$feature" ] || fail "a feature that is off by default was installed"
verify
plutil -lint "$app/Contents/Info.plist"
[ "$(lipo -archs "$app/Contents/MacOS/HelloDesktop")" = arm64 ] || fail "wrong architecture"
[ "$(stat -f '%Su:%Sg %Lp' "$app/Contents/MacOS/HelloDesktop.dll")" = "root:wheel 644" ] || fail "wrong owner or permissions"
sips -g pixelWidth "$app/Contents/Resources/AppIcon.icns" | grep -q 'pixelWidth: 1024' || fail "macOS can't read the icon"

# Opens the file through its file type, not by naming the app.
echo hello > "$work/test.hello"
opened=
for _ in 1 2 3 4 5; do open --stdout "$work/log" "$work/test.hello" && opened=1 && break; sleep 2; done
[ -n "$opened" ] || fail "no app opens .hello files"
sleep 10
pgrep -x HelloDesktop >/dev/null || fail "the app did not start or crashed"
[ -z "$shots" ] || { mkdir -p "$shots"; screencapture -x "$shots/hello-desktop.png" || true; }
# Reads what the running app says it opened.
said() { for _ in 1 2 3 4 5 6 7 8 9 10; do grep -q "Opened: $1" "$work/log" && return; sleep 1; done; cat "$work/log"; fail "the app did not open: $1"; }
said test.hello
open "hello-desktop://new?text=Hi"
said "From a link"
pkill -x HelloDesktop
"$app/Contents/MacOS/tools/hello" show "$app/Contents/MacOS/guide/Welcome.hello" | grep -q Welcome || fail "the command-line tool or the default feature is missing"

# Ticks the checkbox, as a user would.
cat > "$work/changes.plist" <<XML
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><array><dict>
  <key>choiceIdentifier</key><string>$id.feature.Examples</string>
  <key>choiceAttribute</key><string>selected</string>
  <key>attributeSetting</key><integer>1</integer>
</dict></array></plist>
XML
sudo installer -applyChoiceChangesXML "$work/changes.plist" -pkg "$pkg" -target /
[ -f "$feature/examples/first.hello" ] || fail "the feature did not add its files"
verify
[ "$(checked)" = 1 ] || fail "an upgrade would not update the feature"

# The Intel installer: right architecture, and the app is complete.
pkgutil --expand-full "$(ls "$folder"/hello-desktop-*-x64.pkg)" "$work/x64"
intel=$(find "$work/x64" -name HelloDesktop -type f)
[ "$(lipo -archs "$intel")" = x86_64 ] || fail "wrong architecture in the Intel installer"
grep -q 'hostArchitectures="x86_64"' "$work/x64/Distribution" || fail "the Intel installer has the wrong architecture"
echo "OK"
