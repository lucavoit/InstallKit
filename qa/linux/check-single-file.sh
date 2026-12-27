#!/usr/bin/env bash
# Starts the HelloDesktop sample as an AppImage and as a Flatpak on a virtual display, and checks what each contains.
# Needs Xvfb, xprop, xwininfo, desktop-file-validate, FUSE, and flatpak with the Freedesktop runtime. Used by CI on Ubuntu.
#
#   qa/linux/check-single-file.sh path/to/folder [appimage|flatpak]
set -euo pipefail
folder=$(realpath "$1")
only=${2:-}
id=com.contoso.HelloDesktop
work=$(mktemp -d)
fail() { echo "FAILED: $*" >&2; exit 1; }

export DISPLAY=:78
Xvfb :78 -screen 0 1024x768x24 >/dev/null 2>&1 & display=$!
app=
trap 'kill $app $display 2>/dev/null || true; rm -rf "$work"' EXIT
sleep 1

# Runs a command, waits for the window of the app, checks its class and closes it.
check_window() {
  "$@" >"$work/log" 2>&1 & app=$!
  for _ in $(seq 60); do
    xwininfo -name "Hello Desktop" >/dev/null 2>&1 && break
    sleep 0.5
  done
  class=$(xprop -name "Hello Desktop" WM_CLASS 2>/dev/null) || { cat "$work/log"; fail "the window did not open: $1"; }
  [[ "$class" == *'"HelloDesktop"'* ]] || fail "the window class is '$class'"
  xkill_id=$(xwininfo -name "Hello Desktop" | sed -n 's/.*Window id: \(0x[0-9a-f]*\).*/\1/p')
  xkill -id "$xkill_id" >/dev/null
  wait $app || true
  app=
}

check_desktop_file() {
  desktop-file-validate "$1"
  grep -q '^MimeType=application/x-hello-desktop-hello;x-scheme-handler/hello-desktop;$' "$1" || fail "$1 has no file type or link"
}

echo hello > "$work/test.hello"

if [ "$only" != flatpak ]; then
  appimage=$(ls "$folder"/hello-desktop-[0-9]*.AppImage)
  (cd "$work" && "$appimage" --appimage-extract >/dev/null)
  check_desktop_file "$work/squashfs-root/usr/share/applications/$id.desktop"
  [ -f "$work/squashfs-root/usr/share/mime/packages/$id.xml" ] || fail "the AppImage has no file type definition"
  [ -f "$work/squashfs-root/usr/share/icons/hicolor/256x256/apps/$id.png" ] || fail "the AppImage has no icon"
  [ ! -e "$work/squashfs-root/usr/bin/_app/examples" ] || fail "a feature that is off by default is in the AppImage"
  check_window "$appimage" "$work/test.hello"
  echo "OK: $(basename "$appimage")"
fi

if [ "$only" != appimage ]; then
  flatpak=$(ls "$folder"/hello-desktop-[0-9]*.flatpak)
  flatpak install --user -y --noninteractive --bundle "$flatpak"
  exports=$HOME/.local/share/flatpak/exports/share
  check_desktop_file "$exports/applications/$id.desktop"
  [ -f "$exports/mime/packages/$id.xml" ] || fail "the Flatpak has no file type definition"
  [ -f "$exports/icons/hicolor/256x256/apps/$id.png" ] || fail "the Flatpak has no icon"
  permissions=$(flatpak info --user --show-permissions $id)
  [[ "$permissions" == *x11* && "$permissions" != *network* ]] || fail "the Flatpak has other permissions: $permissions"
  check_window flatpak run --user $id
  flatpak run --user --command=hello $id show /app/bin/_app/guide/Welcome.hello | grep -q Welcome || fail "the command-line tool or the default feature is missing"
  example=/app/bin/_app/examples/first.hello
  has_example() { flatpak run --user --command=test $id -f $example; }
  ! has_example || fail "a feature that is off by default is in the Flatpak"
  flatpak install --user -y --noninteractive --bundle "$folder"/hello-desktop-examples-[0-9]*.flatpak
  has_example || fail "the feature's Flatpak did not add its files"
  flatpak uninstall --user -y --noninteractive $id.Examples
  ! has_example || fail "removing the feature left its files"
  flatpak install --user -y --noninteractive --bundle "$folder"/hello-desktop-examples-[0-9]*.flatpak
  flatpak uninstall --user -y --noninteractive $id
  [[ "$(flatpak list --user --all --columns=application)" != *$id* ]] || fail "the feature is left after uninstalling the app"
  [ ! -e "$exports/applications/$id.desktop" ] || fail "the menu entry is left after uninstalling"
  echo "OK: $(basename "$flatpak")"
fi
