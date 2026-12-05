#!/bin/sh
set -eu

format=$1
previous=$2
next=$3
installer=$4

case "$format" in
    deb)
        apt-get -y --no-install-recommends install "$previous"
        version=$(dpkg-deb -f "$next" Version)
        ;;
    rpm)
        dnf -y --setopt=install_weak_deps=False install "$previous"
        version=$(rpm -qp --qf '%{VERSION}' "$next")
        ;;
    *) exit 2 ;;
esac
digest=$(sha256sum "$next")
digest=${digest%% *}
size=$(stat -c %s "$next")
# The 2.0.9 baseline predates the updater, so give the test installation its new entry point.
install -Dm755 "$installer" /usr/lib/shelly-desk/apply-update
printf '%s\n' "$format" >/usr/lib/shelly-desk/linux-package
if /usr/lib/shelly-desk/apply-update "$format" "$digest" "$size" "$version" </dev/null; then
    echo "The update accepted an incomplete package." >&2
    exit 1
fi

# Install the new package into the old app's system location, then test the launcher.
/usr/lib/shelly-desk/apply-update "$format" "$digest" "$size" "$version" <"$next"
[ "$(cat /usr/lib/shelly-desk/linux-package)" = "$format" ]
desktop-file-validate /usr/share/applications/shelly-desk.desktop
sh "$(dirname "$0")/smoke.sh" /usr/bin/shelly-desk
