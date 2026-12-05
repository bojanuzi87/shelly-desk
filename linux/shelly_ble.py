"""BlueZ transport used by Shelly Desk. Results are returned as JSON on stdout."""

import base64
import json
import re
import sys
import time

try:
    import dbus
except ImportError:
    sys.exit("SHELLY_LINUX_BLE_SETUP")

BLUEZ = "org.bluez"
ADAPTER = BLUEZ + ".Adapter1"
DEVICE = BLUEZ + ".Device1"
SERVICE = BLUEZ + ".GattService1"
CHARACTERISTIC = BLUEZ + ".GattCharacteristic1"
RPC = "5f6d4f53-5f52-5043-5f53-56435f49445f"
SHELLY_BLU = "de8a5aac-a99b-c315-0c80-60d4cbb51225"
BTHOME = "0000fcd2-0000-1000-8000-00805f9b34fb"
TX = "5f6d4f53-5f52-5043-5f74-785f63746c5f"
RX = "5f6d4f53-5f52-5043-5f72-785f63746c5f"
DATA = "5f6d4f53-5f52-5043-5f64-6174615f5f5f"
SHELLY_COMPANY = 0x0BA9
BLU_MODELS = {
    1: ("Shelly BLU Button1", "SBBT-002C"),
    2: ("Shelly BLU Door/Window", "SBDW-002C"),
    3: ("Shelly BLU H&T", "SBHT-003C"),
    5: ("Shelly BLU Motion", "SBMO-003Z"),
    6: ("Shelly BLU Wall Switch 4", "SBBT-004CEU"),
    7: ("Shelly BLU RC Button 4", "SBBT-004CUS"),
    8: ("Shelly BLU TRV", "SBTR-001AEU"),
    9: ("Shelly BLU Remote", "SBRC-005B"),
    11: ("Shelly BLU Weather Station", "SBWS-90CM"),
    12: ("Shelly BLU H&T Display ZB", "SBHT-103C"),
}


def describe_advertisement(info):
    name = str(info.get("Name", ""))
    uuids = set(info.get("UUIDs", ())) | set(info.get("ServiceData", {}).keys())
    manufacturer = info.get("ManufacturerData", {}).get(SHELLY_COMPANY)
    if "Address" not in info or (
        not name.lower().startswith("shelly") and not ({RPC, SHELLY_BLU} & uuids) and manufacturer is None
    ):
        return None

    data = bytes(manufacturer) if manufacturer is not None else b""
    model = None
    rpc_flag = None
    while data:
        kind = data[0]
        length = {1: 2, 10: 6, 11: 2}.get(kind)
        if length is None or len(data) <= length:
            break
        if kind == 1:
            rpc_flag = bool(data[1] & 4)
        elif kind == 11:
            model = BLU_MODELS.get(int.from_bytes(data[1:3], "little"))
        data = data[length + 1:]
    generic_rpc = (name.lower().startswith("shelly") and model is None and not ({SHELLY_BLU, BTHOME} & uuids)
                   and not re.match(r"^Shelly[ _-]*BLU", name, re.IGNORECASE))
    return {
        "address": str(info["Address"]),
        "name": name or (model[0] if model else "Shelly BLE"),
        "model": model[1] if model else None,
        "rpc": RPC in uuids or (rpc_flag if rpc_flag is not None else generic_rpc),
    }


def collect_advertisements(objects, adapter, baseline, devices):
    for path, entry in objects.items():
        info = entry.get(DEVICE, {})
        if info.get("Adapter") != adapter:
            continue
        prior = baseline.get(path, {}).get(DEVICE, {})
        if (path in baseline and "RSSI" not in info and not info.get("Connected") and
                all(info.get(field) == prior.get(field) for field in ("ManufacturerData", "ServiceData"))):
            continue
        if (device := describe_advertisement(info)) is not None:
            devices[device["address"]] = device


class Bluez:
    def __init__(self, seconds):
        self.deadline = time.monotonic() + seconds
        self.bus = dbus.SystemBus()
        self.manager = self.interface("/", "org.freedesktop.DBus.ObjectManager")

    def interface(self, path, interface):
        return dbus.Interface(self.bus.get_object(BLUEZ, path, introspect=False), interface)

    def call(self, operation, *args):
        remaining = self.deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError("Bluetooth operation timed out.")
        return operation(*args, timeout=remaining)

    def objects(self):
        return self.call(self.manager.GetManagedObjects)

    def scan(self):
        baseline = self.objects()
        adapters = [(path, interface[ADAPTER]) for path, interface in baseline.items() if ADAPTER in interface]
        if not adapters:
            raise ValueError("SHELLY_LINUX_BLE_NO_ADAPTER")
        path, details = next(((p, d) for p, d in adapters if d.get("Powered")), adapters[0])
        if not details.get("Powered"):
            try:
                properties = self.interface(path, "org.freedesktop.DBus.Properties")
                self.call(properties.Set, ADAPTER, "Powered", dbus.Boolean(True, variant_level=1))
            except dbus.DBusException as error:
                raise ValueError("SHELLY_LINUX_BLE_OFF") from error
        adapter = self.interface(path, ADAPTER)
        self.call(adapter.SetDiscoveryFilter, dbus.Dictionary({"Transport": "le"}, signature="sv"))
        self.call(adapter.StartDiscovery)
        try:
            devices = {}
            end = min(time.monotonic() + 8, self.deadline - 0.5)
            while time.monotonic() < end:
                collect_advertisements(self.objects(), path, baseline, devices)
                time.sleep(min(0.35, max(0, end - time.monotonic())))
            return list(devices.values())
        finally:
            try:
                adapter.StopDiscovery(timeout=1)
            except dbus.DBusException:
                pass

    def device(self, address):
        def find():
            return next(((path, interfaces[DEVICE]) for path, interfaces in self.objects().items()
                         if interfaces.get(DEVICE, {}).get("Address") == address.upper()), None)

        match = find()
        if match is None:
            self.scan()
            match = find()
        if match is not None:
            return match
        raise ValueError("Bluetooth device is out of range. Scan again.")

    def pair(self, address):
        path, info = self.device(address)
        if not info.get("Paired"):
            try:
                self.call(self.interface(path, DEVICE).Pair)
            except dbus.DBusException as error:
                raise ValueError("Bluetooth pairing failed") from error

    def rpc(self, address, request):
        path, info = self.device(address)
        device = self.interface(path, DEVICE)
        opened = not info.get("Connected")
        if opened:
            self.call(device.Connect)
        try:
            return self.exchange(path, request)
        finally:
            if opened:
                try:
                    device.Disconnect(timeout=1)
                except dbus.DBusException:
                    pass

    def exchange(self, device_path, request):
        props = self.interface(device_path, "org.freedesktop.DBus.Properties")
        while not self.call(props.Get, DEVICE, "ServicesResolved"):
            time.sleep(0.1)
        objects = self.objects()
        services = {path for path, interfaces in objects.items()
                    if (service := interfaces.get(SERVICE, {})).get("Device") == device_path and service.get("UUID") == RPC}
        channels = {str(characteristic["UUID"]): self.interface(path, CHARACTERISTIC)
                    for path, interfaces in objects.items()
                    if (characteristic := interfaces.get(CHARACTERISTIC, {})).get("Service") in services}
        if not {TX, RX, DATA}.issubset(channels):
            raise ValueError("Shelly BLE RPC service is unavailable. Check range, RPC over Bluetooth, and pairing.")
        options = dbus.Dictionary({}, signature="sv")
        write_options = dbus.Dictionary({"type": "request"}, signature="sv")
        self.call(channels[TX].WriteValue, dbus.ByteArray(len(request).to_bytes(4, "big")), write_options)
        for offset in range(0, len(request), 20):
            self.call(channels[DATA].WriteValue, dbus.ByteArray(request[offset:offset + 20]), write_options)
        request_id = json.loads(request)["id"]
        while True:
            header = bytes(self.call(channels[RX].ReadValue, options))
            if len(header) != 4:
                raise ValueError("Invalid Shelly Bluetooth response header.")
            length = int.from_bytes(header, "big")
            if length == 0:
                time.sleep(0.1)
                continue
            if length > 262144:
                raise ValueError("Invalid Shelly Bluetooth response length.")
            frame = bytearray()
            while len(frame) < length:
                chunk = self.call(channels[DATA].ReadValue, options)
                if not chunk or len(frame) + len(chunk) > length:
                    raise ValueError("Invalid Shelly Bluetooth frame size.")
                frame.extend(chunk)
            response = json.loads(frame)
            if response.get("id") == request_id:
                return response


def main():
    mode, address, timeout = sys.argv[1:]
    transport = Bluez(int(timeout))
    if mode == "scan":
        return transport.scan()
    if mode == "pair":
        return transport.pair(address)
    if mode == "rpc":
        return transport.rpc(address, base64.b64decode(sys.stdin.readline(), validate=True))
    raise ValueError("Unknown Bluetooth operation.")


if __name__ == "__main__":
    try:
        print(json.dumps(main()))
    except dbus.DBusException as error:
        name = error.get_dbus_name() or ""
        if name.endswith((".ServiceUnknown", ".NameHasNoOwner", ".FileNotFound")):
            sys.exit("SHELLY_LINUX_BLE_SETUP")
        if name.endswith((".NoReply", ".Timeout")):
            sys.exit("Bluetooth operation timed out.")
        sys.exit("SHELLY_LINUX_BLE_FAILED")
    except (TimeoutError, ValueError) as error:
        sys.exit(str(error))
