#!/usr/bin/env bash
# Installs the HelloDesktop sample package, starts the app on a virtual display, uninstalls it and checks each step.
# Needs root, Xvfb, xprop, xwininfo, desktop-file-validate and gio. Used by CI on Ubuntu (.deb) and Fedora (.rpm).
#
#   qa/linux/check-package.sh path/to/hello-desktop_1.2.3_amd64.deb
set -euo pipefail
package=$(realpath "$1")
fail() { echo "FAILED: $*" >&2; exit 1; }

case "$package" in
  *.deb) apt-get install -y "$package"; remove() { apt-get remove -y hello-desktop; } ;;
  *.rpm) dnf install -y "$package"; remove() { dnf remove -y hello-desktop; } ;;
  *) fail "unknown package type: $package" ;;
esac

[ -x /usr/lib/hello-desktop/HelloDesktop ] || fail "the program is not executable"
[ -f /usr/share/pixmaps/hello-desktop.png ] || fail "the icon is missing"
desktop-file-validate /usr/share/applications/hello-desktop.desktop

echo hello > /tmp/test.hello
# gio reads the MIME database itself; xdg-mime needs a helper program that a minimal Fedora doesn't have.
type=$(gio info -a standard::content-type /tmp/test.hello | sed -n 's/^ *standard::content-type: //p')
[ "$type" = "application/x-hello-desktop-hello" ] || fail ".hello files have the type '$type'"

export DISPLAY=:77
Xvfb :77 -screen 0 1024x768x24 >/dev/null 2>&1 & display=$!
sleep 1
hello-desktop /tmp/test.hello >/tmp/hello.log 2>&1 & app=$!
trap 'kill $app $display 2>/dev/null || true' EXIT
for _ in $(seq 30); do
  xwininfo -name "Hello Desktop" >/dev/null 2>&1 && break
  sleep 0.5
done
xwininfo -name "Hello Desktop" >/dev/null 2>&1 || { cat /tmp/hello.log; fail "the window did not open"; }
class=$(xprop -name "Hello Desktop" WM_CLASS)
wanted=$(sed -n 's/^StartupWMClass=//p' /usr/share/applications/hello-desktop.desktop)
[[ "$class" == *"\"$wanted\""* ]] || fail "the window class is '$class', the menu entry says '$wanted'"
kill $app

remove
for path in /usr/lib/hello-desktop /usr/bin/hello-desktop /usr/share/applications/hello-desktop.desktop /usr/share/mime/packages/hello-desktop.xml /usr/share/pixmaps/hello-desktop.png; do
  [ ! -e "$path" ] && [ ! -L "$path" ] || fail "$path is left after uninstalling"
done
echo "OK: $(basename "$package")"
