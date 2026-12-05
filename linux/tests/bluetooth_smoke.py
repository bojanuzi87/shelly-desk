import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from shelly_ble import BTHOME, DEVICE, RPC, SHELLY_COMPANY, collect_advertisements

adapter = "/org/bluez/hci0"
sensor = {"Adapter": adapter, "Address": "00:00:00:00:00:01", "ManufacturerData": {
    SHELLY_COMPANY: bytes([11, 2, 0]),
}}
relay = {"Adapter": adapter, "Address": "00:00:00:00:00:02", "UUIDs": [RPC], "RSSI": -67}
unrelated = {"Adapter": adapter, "Address": "00:00:00:00:00:03", "UUIDs": [BTHOME]}
stale = {"Adapter": adapter, "Address": "00:00:00:00:00:04", "Name": "shelly-out-of-range"}
baseline = {"stale": {DEVICE: stale}}
found = {}
collect_advertisements({"sensor": {DEVICE: sensor}, "other": {DEVICE: unrelated}, **baseline}, adapter, baseline, found)
collect_advertisements({"relay": {DEVICE: relay}, **baseline}, adapter, baseline, found)
assert {sensor["Address"], relay["Address"]} == found.keys()
assert found[sensor["Address"]]["model"] == "SBDW-002C"
assert found[sensor["Address"]]["rpc"] is False
assert found[relay["Address"]]["rpc"] is True
print("BlueZ discovery retains short-lived Shelly advertisements and handles a missing RSSI.")
