#!/bin/sh
set -eu

root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$root"

case "${1:-$(uname -m)}" in
    x64|x86_64) arch=x64; deb_arch=amd64; rpm_arch=x86_64 ;;
    arm64|aarch64) arch=arm64; deb_arch=arm64; rpm_arch=aarch64 ;;
    *) echo "Use x64 or arm64." >&2; exit 2 ;;
esac

version=$(dotnet msbuild ShellyDesk.csproj -nologo -getProperty:Version)
out="$root/linux/dist"
source="$out/linux-$arch"
[ -x "$source/ShellyDesk" ] || { echo "Run sh linux/build.sh $arch first." >&2; exit 1; }

work=$(mktemp -d)
trap 'rm -rf -- "${work:?}"' EXIT
payload="$work/payload"
install -d "$payload/usr/lib/shelly-desk" "$payload/usr/bin"
cp -a "$source/." "$payload/usr/lib/shelly-desk/"
ln -s ../lib/shelly-desk/ShellyDesk "$payload/usr/bin/shelly-desk"
install -Dm644 linux/shelly-desk.desktop "$payload/usr/share/applications/shelly-desk.desktop"
install -Dm644 linux/shelly-desk.png "$payload/usr/share/icons/hicolor/128x128/apps/shelly-desk.png"
install -Dm644 linux/README.md "$payload/usr/share/doc/shelly-desk/README.md"
install -Dm644 LICENSE.txt "$payload/usr/share/doc/shelly-desk/copyright"
install -Dm755 linux/apply-update.sh "$payload/usr/lib/shelly-desk/apply-update"

printf '%s\n' rpm >"$payload/usr/lib/shelly-desk/linux-package"
rpmbuild -bb --target "$rpm_arch" --define "_topdir $work/rpm" --define "app_version $version" \
    --define "app_payload $payload" linux/shelly-desk.spec
cp "$work/rpm/RPMS/$rpm_arch/shelly-desk-$version-1.$rpm_arch.rpm" "$out/"

install -d "$payload/DEBIAN"
printf '%s\n' deb >"$payload/usr/lib/shelly-desk/linux-package"
cat >"$payload/DEBIAN/control" <<EOF
Package: shelly-desk
Version: $version
Architecture: $deb_arch
Section: utils
Priority: optional
Maintainer: Bojan Uzelac <bojanuzi87@users.noreply.github.com>
Homepage: https://github.com/bojanuzi87/shelly-desk
Depends: libc6, libgcc-s1, libstdc++6, libgssapi-krb5-2, libicu74 | libicu76 | libicu72 | libicu78, libssl3t64 | libssl3, zlib1g, libx11-6, libxext6, libice6, libsm6, libfontconfig1, libgl1, ca-certificates, tzdata, xdg-utils
Recommends: bluez, python3-dbus, libnotify-bin, pkexec
Description: Shelly device manager
 Discover, configure and control Shelly devices from a Linux desktop.
 The Shelly Desk package includes the .NET runtime.
EOF
dpkg-deb --root-owner-group --build "$payload" "$out/shelly-desk_${version}_${deb_arch}.deb"
