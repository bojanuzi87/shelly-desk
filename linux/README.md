# Shelly Desk za Linux

Izaberi paket `linux-x64` za 64-bitni Intel/AMD ili `linux-arm64` za 64-bitni ARM. Paketi uključuju .NET 10, potrebne datoteke aplikacije i pomoćni program za Bluetooth.

```sh
mkdir -p ShellyDesk
tar -xzf ShellyDesk-2.0.9-linux-x64.tar.gz -C ShellyDesk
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

Profil se čuva u `~/.local/share/ShellyDesk/Avalonia` ili ispod `XDG_DATA_HOME`. Prijavi se ponovo u Shelly Cloud na Linuxu. Windows koristi DPAPI, a Linux ima svoj ključ u korisničkom profilu. Kada se pojavi nova verzija za tvoju arhitekturu, **Ažuriranje programa** otvara preuzimanje Linux paketa. Raspakuj ga u novi folder i pokreni aplikaciju iz njega.

## Izgradnja iz koda

Uz .NET 10 SDK možeš da napraviš paket komandom `sh linux/build.sh`. Za drugu arhitekturu navedi `x64` ili `arm64`. Paketi se upisuju u `linux/dist`.
