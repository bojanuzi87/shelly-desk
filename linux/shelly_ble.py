"""BlueZ transport used by Shelly Desk. Results are returned as JSON on stdout."""

import base64
import json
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
        adapters = [(path, interface[ADAPTER]) for path, interface in self.objects().items() if ADAPTER in interface]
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
            time.sleep(min(6, max(0, self.deadline - time.monotonic() - 0.5)))
            devices = []
            for entry in self.objects().values():
                info = entry.get(DEVICE, {})
                if info.get("Adapter") != path or "RSSI" not in info:
                    continue
                name = str(info.get("Name", ""))
                uuids = set(info.get("UUIDs", ())) | set(info.get("ServiceData", {}).keys())
                if not name.lower().startswith("shelly") and not ({RPC, SHELLY_BLU} & uuids):
                    continue
                rpc = RPC in uuids or (name.lower().startswith("shelly") and not ({SHELLY_BLU, BTHOME} & uuids))
                devices.append({"address": str(info["Address"]), "name": name or "Shelly BLE", "rpc": rpc})
            return devices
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
