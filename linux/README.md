# Shelly Desk za Linux

Paketi uključuju .NET 10, datoteke aplikacije i pomoćni program za Bluetooth. Izaberi `amd64` ili `x86_64` za 64-bitni Intel/AMD, odnosno `arm64` ili `aarch64` za 64-bitni ARM.

## Instalacioni paketi

Na Ubuntu ili Debian instaliraj odgovarajući `.deb`. Na Fedori koristi `.rpm`. Primeri za Intel/AMD:

```sh
sudo apt install ./shelly-desk_2.0.10_amd64.deb
# Fedora
sudo dnf install ./shelly-desk-2.0.10-1.x86_64.rpm
```

Otvori **Shelly Desk** iz menija aplikacija ili pokreni `shelly-desk` u terminalu.

## Prenosni paket

Izaberi `linux-x64` za Intel/AMD ili `linux-arm64` za ARM.

```sh
mkdir -p ShellyDesk
tar -xzf ShellyDesk-2.0.10-linux-x64.tar.gz -C ShellyDesk
cd ShellyDesk
./ShellyDesk
```

Za probni režim pokreni `./ShellyDesk --demo`.

## Sistemski paketi

Grafički interfejs koristi X11. U Wayland sesiji potreban je XWayland. Primer za Ubuntu 24.04 za minimalnu instalaciju:

```sh
sudo apt install libx11-6 libice6 libsm6 libfontconfig1 libicu74 libssl3t64 libgssapi-krb5-2 zlib1g ca-certificates xdg-utils
```

Ako koristiš Bluetooth ili obaveštenja na radnoj površini:

```sh
sudo apt install bluez python3-dbus libnotify-bin
sudo systemctl enable --now bluetooth
```

Za uparivanje Bluetooth uređaja koristi aktivnu desktop sesiju sa BlueZ agentom za uparivanje. Tray ikonica i obaveštenja zavise od podrške desktop okruženja. Za LAN i Cloud možeš da koristiš paket i bez Bluetooth zavisnosti.

## Podaci i ažuriranje

Profil se čuva u `~/.local/share/ShellyDesk/Avalonia` ili ispod `XDG_DATA_HOME`. Prijavi se ponovo u Shelly Cloud na Linuxu. Windows koristi DPAPI, a Linux ima svoj ključ u korisničkom profilu.

Ako je Shelly Desk instaliran iz DEB ili RPM paketa verzije 2.0.10 ili novije, automatski preuzima odgovarajući novi paket. Kada završi tekuću radnju, sistem će zatražiti autorizaciju preko Polkit-a. Posle uspešne instalacije Shelly Desk pokreće novu verziju. Otkazanu instalaciju možeš ponovo pokrenuti kroz **Ažuriranje programa**.

Za prelazak sa 2.0.9, prvi put ručno instaliraj noviji DEB ili RPM. U prenosnoj verziji **Ažuriranje programa** otvara preuzimanje `.tar.gz` paketa. Raspakuj ga u novi folder i pokreni aplikaciju iz njega.

## Izgradnja iz koda

Uz .NET 10 SDK možeš da napraviš prenosni paket komandom `sh linux/build.sh`. Za drugu arhitekturu navedi `x64` ili `arm64`. Na računaru sa `dpkg-deb` i `rpmbuild` zatim pokreni `sh linux/package.sh` za DEB i RPM. Paketi se upisuju u `linux/dist`.
