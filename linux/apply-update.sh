#!/bin/sh
set -eu
PATH=/usr/sbin:/usr/bin:/sbin:/bin
export PATH

[ "$#" -eq 4 ] && [ "$(id -u)" -eq 0 ] || exit 1
format=$1
digest=$2
size=$3
version=$4

case "$format" in deb|rpm) ;; *) exit 1 ;; esac
printf '%s\n' "$digest" | grep -Eq '^[a-f0-9]{64}$' || exit 1
printf '%s\n' "$size" | grep -Eq '^[1-9][0-9]{0,8}$' || exit 1
printf '%s\n' "$version" | grep -Eq '^[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}$' || exit 1
[ "$size" -le 167772160 ] || exit 1
[ "$(cat /usr/lib/shelly-desk/linux-package)" = "$format" ] || exit 1

# Copy the verified stream to a root-owned path. The package manager never opens a user-owned path.
stage=$(mktemp -d /var/tmp/shelly-desk-upgrade.XXXXXXXX)
trap 'rm -rf -- "${stage:?}"' EXIT
archive="$stage/shelly-desk.$format"
head -c "$((size + 1))" >"$archive"
[ "$(stat -c %s "$archive")" = "$size" ] || exit 1
actual=$(sha256sum "$archive")
[ "${actual%% *}" = "$digest" ] || exit 1
chmod 755 "$stage"
chmod 644 "$archive"

if [ "$format" = deb ]; then
    [ "$(dpkg-deb -f "$archive" Package)" = shelly-desk ] || exit 1
    [ "$(dpkg-deb -f "$archive" Version)" = "$version" ] || exit 1
    [ "$(dpkg-deb -f "$archive" Architecture)" = "$(dpkg --print-architecture)" ] || exit 1
    installed=$(dpkg-query -W -f='${Version}' shelly-desk)
    if dpkg --compare-versions "$installed" lt "$version"; then
        DEBIAN_FRONTEND=noninteractive apt-get -y --no-remove --no-install-recommends install "$archive"
    fi
    [ "$(dpkg-query -W -f='${db:Status-Status} ${Version}' shelly-desk)" = "installed $version" ]
else
    arch=$(rpm --eval '%{_arch}')
    [ "$(rpm -qp --qf '%{NAME} %{VERSION} %{RELEASE} %{ARCH}' "$archive")" = "shelly-desk $version 1 $arch" ] || exit 1
    installed=$(rpm -q --qf '%{VERSION}' shelly-desk)
    if [ "$installed" != "$version" ]; then
        [ "$(printf '%s\n' "$installed" "$version" | sort -V | tail -n 1)" = "$version" ] || exit 1
        dnf -y --setopt=install_weak_deps=False install "$archive"
    fi
    [ "$(rpm -q --qf '%{VERSION}' shelly-desk)" = "$version" ]
fi
