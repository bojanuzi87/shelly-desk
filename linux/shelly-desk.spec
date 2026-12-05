%global debug_package %{nil}
%global __os_install_post %{nil}

Name:           shelly-desk
Version:        %{app_version}
Release:        1
Summary:        Shelly device manager
License:        GPL-3.0-only
URL:            https://github.com/bojanuzi87/shelly-desk
AutoReqProv:    no
Requires:       glibc, libgcc, libstdc++, libicu, openssl-libs, krb5-libs, zlib-ng-compat
Requires:       libX11, libXext, libICE, libSM, fontconfig, mesa-libGL
Requires:       ca-certificates, tzdata, xdg-utils
Recommends:     bluez, python3-dbus, libnotify, polkit

%description
Discover, configure and control Shelly devices from a Linux desktop.
The Shelly Desk package includes the .NET runtime.

%install
mkdir -p "%{buildroot}"
cp -a "%{app_payload}/." "%{buildroot}"

%files
/usr/bin/shelly-desk
/usr/lib/shelly-desk/
/usr/share/applications/shelly-desk.desktop
/usr/share/icons/hicolor/128x128/apps/shelly-desk.png
%dir /usr/share/doc/shelly-desk
%doc /usr/share/doc/shelly-desk/README.md
%license /usr/share/doc/shelly-desk/copyright
