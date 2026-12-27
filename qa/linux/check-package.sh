#!/usr/bin/env bash
# Installs the HelloDesktop sample package, starts the app on a virtual display, adds and removes the package of its
# optional feature, uninstalls it and checks each step.
# Needs root, Xvfb, xprop, xwininfo, desktop-file-validate and gio. Used by CI on Ubuntu (.deb) and Fedora (.rpm).
#
#   qa/linux/check-package.sh path/to/folder deb
set -euo pipefail
package=$(realpath "$1"/hello-desktop[_-][0-9]*."$2")
examples=$(realpath "$1"/hello-desktop-examples[_-][0-9]*."$2")
fail() { echo "FAILED: $*" >&2; exit 1; }

case "$package" in
  *.deb) install() { apt-get install -y "$@"; }; remove() { apt-get remove -y "$@"; } ;;
  *.rpm) install() { dnf install -y "$@"; }; remove() { dnf remove -y "$@"; } ;;
  *) fail "unknown package type: $package" ;;
esac
[ -f "$package" ] && [ -f "$examples" ] || fail "the packages are missing in $1"
install "$package"

[ -x /usr/lib/hello-desktop/HelloDesktop ] || fail "the program is not executable"
[ -f /usr/share/pixmaps/hello-desktop.png ] || fail "the icon is missing"
desktop-file-validate /usr/share/applications/hello-desktop.desktop
hello show /usr/lib/hello-desktop/guide/Welcome.hello | grep -q Welcome || fail "the command-line tool or the default feature is missing"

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
# The app says what it opened shortly after the window appears.
for _ in $(seq 20); do grep -q "Opened: test.hello" /tmp/hello.log && break; sleep 0.5; done
kill $app
grep -q "Opened: test.hello" /tmp/hello.log || { cat /tmp/hello.log; fail "the app did not open the file"; }

example=/usr/lib/hello-desktop/examples/first.hello
[ ! -e "$example" ] || fail "a feature that is off by default is in the main package"
install "$examples"
[ -f "$example" ] || fail "the feature package did not add its files"
remove hello-desktop-examples
[ ! -e "$example" ] && [ -x /usr/lib/hello-desktop/HelloDesktop ] || fail "removing the feature did not remove only the feature"
install "$examples"

remove hello-desktop # takes the feature with it
for path in /usr/lib/hello-desktop /usr/bin/hello-desktop /usr/bin/hello /usr/share/applications/hello-desktop.desktop /usr/share/mime/packages/hello-desktop.xml /usr/share/pixmaps/hello-desktop.png; do
  [ ! -e "$path" ] && [ ! -L "$path" ] || fail "$path is left after uninstalling"
done
echo "OK: $(basename "$package")"
