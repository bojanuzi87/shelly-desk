# Shelly Desk

[Srpski](#srpski) · [English](#english) · [Deutsch](#deutsch) · [Linux x64 / ARM64](linux/README.md)

## Srpski

Windows aplikacija za upravljanje Shelly uređajima, napravljena u Avalonia UI-ju. Na GitHub stranici [Releases](https://github.com/bojanuzi87/shelly-desk/releases) preuzmite i raspakujte Windows paket x64 ili x86 (32-bitni) i otvorite **ShellyDesk.exe**. Pokretač proverava .NET 10 Runtime pri svakom pokretanju. Ako paket nedostaje, ponudiće preuzimanje sa Microsofta i instalaciju uz vašu potvrdu. Po uspešnoj instalaciji aplikacija se otvara automatski. Za Bluetooth aplikacija koristi ugrađeni Windows PowerShell.

**Ažuriranje programa** proverava nova GitHub izdanja pri pokretanju i dok je aplikacija otvorena. Ikonica iznad **O programu** pokreće proveru odmah. Kada se provereni paket preuzme, pročitajte opis izmena i izaberite ponovno pokretanje odmah ili instalaciju pri zatvaranju. Prvi put raspakujte izdanje 2.0.3 ili novije u folder u koji možete da pišete.

Na **Početnoj tabli** su omiljeni uređaji i prečice do scena. U kartici uređaja pojedinačno uključite Windows obaveštenja o nedostupnosti, povratku veze i prijavljenim alarmima. Tab **Potrošnja** prikazuje trenutnu snagu i procenu potrošnje na osnovu očitavanja dok je Shelly Desk otvoren.

### Uređaji

- **Pretraži mrežu** traži Shelly uređaje preko mDNS-a na lokalnoj IPv4 mreži. Uređaji na drugom segmentu mreže ili sa isključenim otkrivanjem mogu se dodati preko IP adrese ili naziva.
- **Bluetooth** proverava adapter i podršku za BLE. Ako je radio isključen, klik na pretragu pokušava da ga uključi preko Windowsa. Ako Windows to spreči, otvorite **Uređaji → Bluetooth podešavanja Windowsa**. Za uređaje koji podržavaju BLE komande uključite **RPC over Bluetooth** na uređaju. Za modele koji traže uparivanje otvorite režim uparivanja na Shelly uređaju i kliknite **Upari Bluetooth**. BLU senzori koji šalju samo oglase prikazuju se kao otkriveni.
- Dodeljeno ime učitava se iz podešavanja. Aplikacija prikazuje naziv modela, poput **Shelly 1PM Gen3**, prema šifri ili identifikatoru iz API-ja. Originalnu šifru možete videti u tabu **Dijagnostika**. Za zaštićena podešavanja potrebna je prijava na uređaj. Podaci za prijavu ostaju u memoriji do zatvaranja aplikacije.
- Raspoložive komande zavise od prijavljenih kanala. Aplikacija podržava releje, uključivanje i jačinu kompatibilne rasvete, otvaranje i zatvaranje roletni, zaustavljanje i poziciju kod kalibrisanih roletni. Dostupna merenja i ceo odgovor sa statusom mogu se pogledati u detaljima. Kliknite **Osveži stanje** za novo očitavanje.
- Pronađene i ručno dodate veze i omiljeni uređaji automatski se čuvaju u Windows profilu u direktorijumu **%LOCALAPPDATA%\ShellyDesk**. Izaberite **Ukloni sa liste** u pregledu uređaja ili kroz meni **Uređaji** da obrišete zapamćenu vezu. Meni **Prikaz** uključuje osvežavanje stanja izabranog uređaja na približno 20 sekundi.

### Podešavanje uređaja

U tabu **Podešavanje** unosite ime koje Shelly čuva u sopstvenim podešavanjima. Novo ime se prikazuje u listi nakon što ga uređaj potvrdi. Uređaji bez dodeljenog imena označeni su u listi.

U zasebnom tabu **Wi‑Fi** kliknite **Pronađi mreže**. Shelly skenira mreže u svom dometu, a tabela prikazuje SSID, jačinu signala, kanal i zaštitu. Jačina je približno preslikana sa −100 dBm (0%, crveno) do −50 dBm (100%, zeleno). Očitavanje u dBm je u opisu trake. Klik na red popunjava SSID. Možete uneti i skriveni SSID ručno. Unesite lozinku za zaštićenu mrežu i kliknite **Sačuvaj i poveži**.

Kada Shelly potvrdi vezu, njegova Wi‑Fi IP adresa piše u tabovima **Pregled** i **Wi‑Fi**. Ako se IP promeni, aplikacija traži isti MAC na lokalnoj mreži. Ako je Windows povezan na Shelly pristupnu tačku, vratite računar na ciljnu mrežu dok traje provera. Gen1 skeniranje radi u AP režimu. Za novije uređaje koji zahtevaju HTTPS koristite adresu sa sertifikatom kome Windows veruje ili podržanu BLE RPC vezu.

### Shelly Cloud

Za novi lokalni uređaj kliknite **Dodaj na Shelly Cloud** na kartici uređaja. Uključite Cloud vezu ako je isključena, pa otvorite **Shelly Smart Control**. Kad uređaj dodate na isti nalog, Shelly Desk ga pronalazi i prikazuje u grupi **Cloud**.


U tabu **Shelly Cloud** kliknite **Prijavi se e‑poštom** i dovršite prijavu na Shelly stranici u pregledaču. Aplikacija zatim učitava uređaje čiji ste vlasnik na nalogu. Dugme **Učitaj uređaje** ponavlja preuzimanje liste. Tok prijave koristi Shellyjev OAuth pristup za ličnu upotrebu.

Ako Firefox posle prijave ne može da otvori adresu 127.0.0.1, kopirajte celu adresu iz adresne trake. U dnu Shelly Desk-a otvorite **Prosledi adresu iz pregledača**, nalepite je i kliknite **Završi prijavu**. Koristite adresu iz trenutnog pokušaja prijave.

Cloud uređaji u listi imaju oznaku **Cloud**, a lokalni uređaji prikazuju IP adresu ili naziv hosta dok IP još nije očitan. Van lokalne mreže izaberite unos **Cloud** za uređaj koji je dostupan na nalogu. Podržane komande za releje, svetla i roletne koriste Shelly Cloud vezu. Prijava se čuva pomoću Windows DPAPI-ja za trenutnog korisnika. **Odjavi se** uklanja sačuvanu prijavu. Uklanjanje Cloud uređaja iz liste ga sakriva u aplikaciji. Dugme **Prikaži uklonjene** vraća skrivene uređaje.

Ako prijava u pregledaču nije dostupna, **Pristup autorizacionim ključem** prihvata server i ključ iz Shelly Smart Control podešavanja pod **Authorization cloud key** i omogućava ručni unos Device ID-ja.

### Scene

Osvežite stanje svakog uređaja koji želite da koristite, pa u tabu **Scene** napravite scenu i dodajte komande za izabrane kanale. Podržani kanali nude uključivanje, isključivanje, jačinu svetla ili položaj roletne. Sačuvane scene možete preimenovati, promeniti im redosled komandi ili ih obrisati. **Pokreni** izvršava komande redom nakon provere dostupnosti svih uređaja i kanala. Ako izvršavanje stane posle slanja komandi, aplikacija prikazuje koliko je uređaja ili kanala prihvatilo komandu u toj sceni. Ako obrišete uređaj sa liste, uredite scene koje ga koriste ili ga ponovo dodajte.

### Firmver

Aplikacija dok je otvorena proverava zapamćene kompatibilne uređaje u pozadini, po pokretanju i približno svakih 30 minuta. Novu stabilnu verziju označava u listi uređaja i zbirno u tabu **Firmver**. Provera zahteva dostupnu vezu i prijavu ako je uređaj zaštićen. U meniju **Prikaz** možete promeniti automatsku proveru, a u tabu **Firmver** možete zatražiti proveru svih zapamćenih uređaja.

Instalacija se pokreće uz potvrdu sa lokalne mreže ili kompatibilne BLE RPC veze. Traka koristi procenat iz Gen2+ WebSocket događaja kada ga uređaj pošalje, a inače prikazuje trenutnu fazu i čekanje. Aplikacija proverava da li se uređaj javio sa očekivanom verzijom. Ako uređaj prijavi da je potrebno ponovno pokretanje, u tabu **Firmver** pojaviće se dugme za restart uz potvrdu. Putem Shelly Cloud-a prikazuje se informacija o dostupnoj verziji kada je servis prijavljuje.

### Izgradnja iz koda

Potreban je .NET SDK sa podrškom za .NET 10.

~~~powershell
dotnet publish ShellyDesk.csproj -c Release -r win-x64 --self-contained false -o dist/windows-x64
dotnet publish ShellyDesk.csproj -c Release -r win-x86 --self-contained false -o dist/windows-x86
~~~

[Gen1 HTTP API](https://shelly-api-docs.shelly.cloud/gen1/) · [Gen2+ Shelly RPC](https://shelly-api-docs.shelly.cloud/gen2/ComponentsAndServices/Shelly/) · [Bluetooth](https://shelly-api-docs.shelly.cloud/gen2/ComponentsAndServices/BLE/) · [Shelly Cloud prijava i komande](https://shelly-api-docs.shelly.cloud/cloud-control-api/real-time-events/)

## English

Shelly Desk is a Windows application for managing Shelly devices, built with Avalonia UI. Download and extract the Windows x64 or x86 (32-bit) package from [Releases](https://github.com/bojanuzi87/shelly-desk/releases) and open **ShellyDesk.exe**. The launcher checks for .NET 10 Runtime every time it starts. If the runtime is missing, it asks for permission to download it from Microsoft and install it. Shelly Desk opens automatically after successful installation. The app uses the Windows PowerShell that comes with Windows for Bluetooth.

**Application update** checks GitHub Releases at startup and while the application is open. The icon above **About** checks immediately. After a verified package downloads, read its notes and choose Restart now or Install when closing. Start with version 2.0.3 or later, extracted to a folder you can write to.

The **Dashboard** shows favourite devices and scene shortcuts. Enable Windows notifications on individual device cards for reported alarms and changes in availability. **Energy usage** shows current power and estimates energy use from readings collected while Shelly Desk is open.

### Devices

- **Scan local network** discovers Shelly devices over mDNS on the local IPv4 network. Add devices on a different network segment or with discovery disabled by entering their IP address or hostname.
- The Bluetooth scan checks for an adapter and BLE support. If Bluetooth is off, starting a scan asks Windows to turn it on. If Windows blocks this, open **Devices → Windows Bluetooth settings**. Enable **RPC over Bluetooth** on devices that support BLE commands. For models that require pairing, put the Shelly device into pairing mode and select **Pair Bluetooth**. BLU sensors that only send advertisements appear in the discovery results.
- Shelly Desk reads the assigned name from the device settings and identifies the model, such as **Shelly 1PM Gen3**, from its API model code or identifier. The original model code appears in **Diagnostics**. Protected settings require signing in to the device. Device credentials stay in memory until the app closes.
- The available controls depend on the channels the device reports. You can switch relays, turn compatible lights on or off and adjust their brightness, or open, close and stop shutters. Calibrated shutters also support position control. The device details show available readings and the full status response. Select **Refresh** to read the current status again.
- Discovered and manually added connections, along with favourites, are saved in **%LOCALAPPDATA%\ShellyDesk** in your Windows profile. Select **Remove from list** in the device overview or use **Devices → Remove saved device** to remove a saved connection. The **View** menu lets you refresh the selected device automatically about every 20 seconds.

### Device settings

Use the **Settings** tab to change the name stored on the Shelly device. The device list updates once Shelly confirms the change. Devices without an assigned name are marked in the list.

In the **Wi‑Fi** tab, select **Find networks**. The Shelly device scans for networks within range, and the table shows each network's SSID, signal strength, channel and security. The signal bar maps roughly from −100 dBm (0%, red) to −50 dBm (100%, green). Hover over the bar for the dBm reading. Select a row to fill in the SSID, or enter a hidden SSID manually. Enter the password for a protected network and select **Save and connect**.

When Shelly confirms the connection, its Wi‑Fi IP address appears in **Overview** and **Wi‑Fi**. If the address changes, Shelly Desk looks for the same MAC address on the local network. If your PC is connected to the Shelly access point, switch it back to the target network while the app checks the connection. Gen1 devices scan in access point mode. For newer devices that require HTTPS, use an address with a certificate Windows trusts or a supported BLE RPC connection.

### Shelly Cloud

For a new local device, select **Add to Shelly Cloud** on its device card. Enable the Cloud connection if needed, then open **Shelly Smart Control**. Once you add the device to the same account, Shelly Desk finds it and displays it in the **Cloud** group.


Select **Sign in with email** in the Shelly Cloud tab and finish signing in on the Shelly website in your browser. The app loads the devices you own on that account. Select **Refresh Cloud devices** to load the list again. This sign-in flow uses Shelly's OAuth access for personal use.

If Firefox cannot open 127.0.0.1 after sign-in, copy the full URL from its address bar. At the bottom of Shelly Desk, expand **Complete sign-in manually**, paste the URL and select **Complete sign-in**. Use the URL from the current sign-in attempt.

Cloud devices are labelled **Cloud**. Local devices show their IP address or their hostname until the address is known. When you are away from the local network, select the device's **Cloud** entry if it is available on your account. Supported relay, light and shutter commands then go through Shelly Cloud. The app protects the saved sign-in with Windows DPAPI for the current user. Select **Sign out** to remove it. Removing a Cloud device from the list hides it in the app. Select **Show removed devices** to bring hidden devices back.

If browser sign-in is unavailable, choose **Access with an authorisation key**. Enter the server and key from **Authorization cloud key** in the Shelly Smart Control settings, then enter the device ID manually.

### Scenes

Refresh each device you want to use, then create a scene in **Scenes** and add commands for the desired channels. Supported channels offer on, off, brightness or shutter position controls. You can rename or delete saved scenes and reorder their commands. **Start** checks all devices and channels for availability, then runs the commands in order. If a scene stops after sending some commands, Shelly Desk shows how many devices or channels accepted a command. If you remove a device from the list, edit the scenes that use it or add the device again.

### Firmware

While open, Shelly Desk checks saved compatible devices for firmware updates at startup and roughly every 30 minutes. It marks new stable versions in the device list and summarises them in **Firmware**. The device must be reachable, and protected devices require sign-in. Use **View** to change the automatic check setting or **Firmware** to check all saved devices on demand.

Confirm installation over the local network or a compatible BLE RPC connection. The progress bar shows the percentage from Gen2+ WebSocket events when the device supplies it. Otherwise, it shows the current stage and when the app is waiting. Shelly Desk checks that the device comes back with the expected version. If the device requires a restart, **Firmware** shows a restart button that asks for confirmation. For Cloud devices, the app displays the available version when the service reports it.

### Build from source

Install the .NET SDK with support for .NET 10.

~~~powershell
dotnet publish ShellyDesk.csproj -c Release -r win-x64 --self-contained false -o dist/windows-x64
dotnet publish ShellyDesk.csproj -c Release -r win-x86 --self-contained false -o dist/windows-x86
~~~

[Gen1 HTTP API](https://shelly-api-docs.shelly.cloud/gen1/) · [Gen2+ Shelly RPC](https://shelly-api-docs.shelly.cloud/gen2/ComponentsAndServices/Shelly/) · [Bluetooth](https://shelly-api-docs.shelly.cloud/gen2/ComponentsAndServices/BLE/) · [Shelly Cloud sign-in and commands](https://shelly-api-docs.shelly.cloud/cloud-control-api/real-time-events/)

## Deutsch

Shelly Desk ist eine Windows-Anwendung zur Verwaltung von Shelly-Geräten mit Avalonia UI. Lade das Windows-Paket für x64 oder x86 (32 Bit) unter [Releases](https://github.com/bojanuzi87/shelly-desk/releases) herunter und entpacke es und öffne **ShellyDesk.exe**. Das Startprogramm prüft bei jedem Start, ob .NET 10 Runtime installiert ist. Falls das Paket fehlt, bietet es an, die Laufzeit von Microsoft herunterzuladen und nach deiner Bestätigung zu installieren. Nach erfolgreicher Installation öffnet sich Shelly Desk automatisch. Für Bluetooth nutzt die Anwendung das in Windows enthaltene Windows PowerShell.

Die **Programmaktualisierung** prüft beim Start und während der Nutzung GitHub Releases. Das Symbol über **Über das Programm** startet die Prüfung sofort. Nach dem Download eines geprüften Pakets kannst du die Versionshinweise lesen und zwischen einem sofortigen Neustart und der Installation beim Beenden wählen. Entpacke zuerst Version 2.0.3 oder neuer in einen beschreibbaren Ordner.

Die **Übersicht** zeigt Favoriten und Szenen-Verknüpfungen. Windows-Benachrichtigungen für Alarme und Verbindungsänderungen werden pro Gerät aktiviert. **Energieverbrauch** zeigt die aktuelle Leistung und schätzt den Verbrauch aus Messwerten, die bei geöffnetem Shelly Desk erfasst werden.

### Geräte

- **Lokales Netzwerk durchsuchen** findet Shelly-Geräte per mDNS im lokalen IPv4-Netz. Geräte in einem anderen Netzwerksegment oder mit deaktivierter Erkennung kannst du per IP-Adresse oder Hostname hinzufügen.
- Die Bluetooth-Suche prüft, ob ein Adapter vorhanden ist und BLE unterstützt wird. Ist Bluetooth ausgeschaltet, versucht die Anwendung beim Start der Suche, es über Windows einzuschalten. Falls Windows dies blockiert, öffne **Geräte → Windows-Bluetooth-Einstellungen**. Aktiviere **RPC over Bluetooth** auf Geräten, die BLE-Befehle unterstützen. Versetze Modelle, die eine Kopplung erfordern, in den Kopplungsmodus und wähle **Bluetooth koppeln**. BLU-Sensoren, die nur Werbepakete senden, erscheinen in den Suchergebnissen.
- Shelly Desk liest den vergebenen Gerätenamen aus den Einstellungen und ermittelt das Modell, etwa **Shelly 1PM Gen3**, anhand der Modellkennung oder Geräte-ID aus der API. In **Diagnose** findest du die ursprüngliche Modellkennung. Für geschützte Einstellungen ist eine Anmeldung am Gerät erforderlich. Die Zugangsdaten bleiben bis zum Schließen der Anwendung im Arbeitsspeicher.
- Welche Befehle verfügbar sind, hängt von den gemeldeten Kanälen ab. Du kannst Relais schalten, kompatible Leuchten ein- und ausschalten und deren Helligkeit einstellen sowie Rollläden öffnen, schließen und anhalten. Bei kalibrierten Rollläden kannst du auch die Position vorgeben. Die Gerätedetails zeigen verfügbare Messwerte und die vollständige Statusantwort. Wähle **Aktualisieren**, um den aktuellen Status abzurufen.
- Gefundene oder manuell hinzugefügte Verbindungen und Favoriten werden in **%LOCALAPPDATA%\ShellyDesk** in deinem Windows-Profil gespeichert. Mit **Aus Liste entfernen** in der Geräteübersicht oder **Geräte → Gespeichertes Gerät entfernen** löschst du eine gespeicherte Verbindung. Im Menü **Ansicht** kannst du den Status des ausgewählten Geräts etwa alle 20 Sekunden automatisch aktualisieren lassen.

### Geräteeinstellungen

Im Tab **Einstellungen** kannst du den Namen ändern, den das Shelly-Gerät in seiner Konfiguration speichert. Sobald das Gerät die Änderung bestätigt, erscheint der neue Name in der Liste. Geräte ohne vergebenen Namen sind dort gekennzeichnet.

Wähle im Tab **Wi‑Fi** die Schaltfläche **Netzwerke suchen**. Das Shelly-Gerät sucht nach Netzen in Reichweite. Die Tabelle zeigt SSID, Signalstärke, Kanal und Sicherheit. Die Signalstärke reicht ungefähr von −100 dBm (0 %, rot) bis −50 dBm (100 %, grün). Der genaue dBm-Wert erscheint, wenn du den Mauszeiger über den Balken bewegst. Wähle eine Zeile aus, um die SSID zu übernehmen. Eine versteckte SSID kannst du auch manuell eingeben. Gib bei einem geschützten Netz das Passwort ein und wähle **Speichern und verbinden**.

Sobald Shelly die Verbindung bestätigt, steht seine WLAN-IP-Adresse in **Übersicht** und **Wi‑Fi**. Ändert sich die Adresse, sucht Shelly Desk im lokalen Netz nach derselben MAC-Adresse. Falls Windows mit dem Shelly-Zugangspunkt verbunden ist, wechsle während der Verbindungsprüfung zurück ins Zielnetz. Gen1-Geräte suchen im Zugangspunktmodus. Verwende bei neueren Geräten, die HTTPS voraussetzen, eine Adresse mit einem von Windows als vertrauenswürdig eingestuften Zertifikat oder eine unterstützte BLE-RPC-Verbindung.

### Shelly Cloud

Wähle für ein neues lokales Gerät **Zu Shelly Cloud hinzufügen** auf der Gerätekarte. Aktiviere bei Bedarf die Cloud-Verbindung und öffne **Shelly Smart Control**. Sobald du das Gerät demselben Konto hinzufügst, erscheint es in Shelly Desk in der Gruppe **Cloud**.


Wähle im Shelly-Cloud-Tab **Per E-Mail anmelden** und schließe die Anmeldung auf der Shelly-Website im Browser ab. Shelly Desk lädt die Geräte, die dir auf diesem Konto gehören. Mit **Cloud-Geräte aktualisieren** rufst du die Liste erneut ab. Die Anmeldung nutzt Shellys OAuth-Zugang für den persönlichen Gebrauch.

Falls Firefox nach der Anmeldung 127.0.0.1 nicht öffnen kann, kopiere die vollständige URL aus der Adressleiste. Öffne unten in Shelly Desk **Anmeldung manuell abschließen**, füge die URL ein und wähle **Anmeldung abschließen**. Verwende die URL aus dem aktuellen Anmeldeversuch.

Cloud-Geräte tragen die Kennzeichnung **Cloud**. Lokale Geräte zeigen ihre IP-Adresse oder den Hostnamen, solange die Adresse noch nicht bekannt ist. Außerhalb des lokalen Netzes wählst du den **Cloud**-Eintrag des Geräts, sofern es über dein Konto erreichbar ist. Unterstützte Befehle für Relais, Leuchten und Rollläden laufen dann über Shelly Cloud. Windows DPAPI schützt die gespeicherte Anmeldung für den aktuellen Windows-Benutzer. Mit **Abmelden** entfernst du die gespeicherte Anmeldung. Wenn du ein Cloud-Gerät aus der Liste entfernst, blendet Shelly Desk es aus. Mit **Entfernte Geräte anzeigen** holst du ausgeblendete Geräte zurück.

Wenn die Anmeldung im Browser nicht verfügbar ist, wähle **Zugriff mit Autorisierungsschlüssel**. Gib den Server und den Schlüssel aus **Authorization cloud key** in den Einstellungen von Shelly Smart Control ein. Anschließend kannst du die Geräte-ID manuell eingeben.

### Szenen

Aktualisiere den Status aller Geräte, die du verwenden möchtest. Erstelle dann unter **Szenen** eine Szene und füge Befehle für die gewünschten Kanäle hinzu. Je nach Kanal kannst du Geräte ein- und ausschalten, die Helligkeit ändern oder eine Rollladenposition vorgeben. Du kannst gespeicherte Szenen umbenennen oder löschen und die Reihenfolge ihrer Befehle ändern. **Starten** prüft zunächst, ob alle Geräte und Kanäle erreichbar sind, und führt die Befehle anschließend der Reihe nach aus. Bricht eine Szene nach dem Senden einiger Befehle ab, zeigt Shelly Desk an, wie viele Geräte oder Kanäle einen Befehl angenommen haben. Wenn du ein Gerät aus der Liste entfernst, passe die betreffenden Szenen an oder füge das Gerät erneut hinzu.

### Firmware

Shelly Desk prüft beim Start und danach etwa alle 30 Minuten im Hintergrund, ob es Firmware-Updates für gespeicherte kompatible Geräte gibt. Neue stabile Versionen werden in der Geräteliste markiert und im Tab **Firmware** zusammengefasst. Das Gerät muss erreichbar sein. Bei geschützten Geräten ist eine Anmeldung erforderlich. Unter **Ansicht** kannst du die automatische Prüfung einstellen. Unter **Firmware** kannst du alle gespeicherten Geräte manuell prüfen.

Bestätige die Installation über das lokale Netzwerk oder eine kompatible BLE-RPC-Verbindung. Der Fortschrittsbalken zeigt den Prozentwert aus Gen2+-WebSocket-Ereignissen an, sofern das Gerät ihn liefert. Andernfalls zeigt er die aktuelle Phase an und meldet, wenn die Anwendung auf das Gerät wartet. Shelly Desk prüft, ob sich das Gerät mit der erwarteten Version wieder meldet. Falls das Gerät einen Neustart benötigt, erscheint unter **Firmware** eine Schaltfläche, die vor dem Neustart um Bestätigung bittet. Bei Cloud-Geräten zeigt die Anwendung die verfügbare Version an, wenn der Dienst sie meldet.

### Aus dem Quellcode erstellen

Installiere das .NET SDK mit Unterstützung für .NET 10.

~~~powershell
dotnet publish ShellyDesk.csproj -c Release -r win-x64 --self-contained false -o dist/windows-x64
dotnet publish ShellyDesk.csproj -c Release -r win-x86 --self-contained false -o dist/windows-x86
~~~

[Gen1 HTTP API](https://shelly-api-docs.shelly.cloud/gen1/) · [Gen2+ Shelly RPC](https://shelly-api-docs.shelly.cloud/gen2/ComponentsAndServices/Shelly/) · [Bluetooth](https://shelly-api-docs.shelly.cloud/gen2/ComponentsAndServices/BLE/) · [Shelly Cloud – Anmeldung und Befehle](https://shelly-api-docs.shelly.cloud/cloud-control-api/real-time-events/)
