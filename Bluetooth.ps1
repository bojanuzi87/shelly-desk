param(
    [Parameter(Mandatory = $true)][ValidateSet('scan', 'pair', 'rpc')][string]$Mode,
    [AllowEmptyString()][string]$Address = '',
    [int]$TimeoutSeconds = 12
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)

try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
        $_.GetParameters().Length -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq ('IAsyncOperation' + [char]96 + '1')
    } | Select-Object -First 1

    function Wait-WinRt($Operation, [type]$ResultType) {
        $task = $asTask.MakeGenericMethod($ResultType).Invoke($null, @($Operation))
        $remaining = [Math]::Max(1, [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds)
        if (-not $task.Wait($remaining)) { throw 'Bluetooth operation timed out.' }
        return ,$task.GetAwaiter().GetResult()
    }

    $null = [Windows.Devices.Bluetooth.BluetoothAdapter, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
    $null = [Windows.Devices.Bluetooth.BluetoothLEDevice, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
    $null = [Windows.Devices.Bluetooth.BluetoothAddressType, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
    $null = [Windows.Devices.Enumeration.DevicePairingResult, Windows.Devices.Enumeration, ContentType=WindowsRuntime]
    $null = [Windows.Devices.Radios.Radio, Windows.System.Devices, ContentType=WindowsRuntime]
    $null = [Windows.Devices.Radios.RadioAccessStatus, Windows.System.Devices, ContentType=WindowsRuntime]
    $null = [Windows.Devices.Radios.RadioState, Windows.System.Devices, ContentType=WindowsRuntime]
    $null = [Windows.Storage.Streams.DataWriter, Windows.Storage.Streams, ContentType=WindowsRuntime]
    $bufferToArray = [System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions].GetMethods() |
        Where-Object { $_.Name -eq 'ToArray' -and $_.GetParameters().Length -eq 1 } | Select-Object -First 1
    $rpcService = [Guid]'5f6d4f53-5f52-5043-5f53-56435f49445f'
    $bluService = [Guid]'de8a5aac-a99b-c315-0c80-60d4cbb51225'

    function Read-Buffer($Buffer) {
        # Windows PowerShell cannot bind the raw COM object to IBuffer directly.
        return ,$bufferToArray.Invoke($null, @($Buffer))
    }

    function Get-DefaultAdapter {
        return ,(Wait-WinRt ([Windows.Devices.Bluetooth.BluetoothAdapter]::GetDefaultAsync()) ([Windows.Devices.Bluetooth.BluetoothAdapter]))
    }

    $adapter = Get-DefaultAdapter
    $radio = if ($null -ne $adapter) {
        Wait-WinRt ($adapter.GetRadioAsync()) ([Windows.Devices.Radios.Radio])
    } else {
        $radios = Wait-WinRt ([Windows.Devices.Radios.Radio]::GetRadiosAsync()) ([System.Collections.Generic.IReadOnlyList[Windows.Devices.Radios.Radio]])
        $radios | Where-Object { $_.Kind.ToString() -eq 'Bluetooth' } | Select-Object -First 1
    }
    if ($null -eq $adapter -and $null -eq $radio) { throw 'SHELLY_BLE_NO_ADAPTER' }
    if ($null -ne $radio -and $radio.State.ToString() -eq 'Disabled') { throw 'SHELLY_BLE_DISABLED' }
    if ($null -ne $radio -and $radio.State.ToString() -eq 'Off') {
        if ($Mode -ne 'scan') { throw 'SHELLY_BLE_OFF' }
        try {
            $access = Wait-WinRt ([Windows.Devices.Radios.Radio]::RequestAccessAsync()) ([Windows.Devices.Radios.RadioAccessStatus])
            if ($access.ToString() -ne 'Allowed') { throw 'Access denied' }
            $result = Wait-WinRt ($radio.SetStateAsync([Windows.Devices.Radios.RadioState]::On)) ([Windows.Devices.Radios.RadioAccessStatus])
            if ($result.ToString() -ne 'Allowed') { throw 'Access denied' }
            for ($attempt = 0; $attempt -lt 12 -and $radio.State.ToString() -ne 'On'; $attempt++) {
                Start-Sleep -Milliseconds 250
            }
        } catch { throw 'SHELLY_BLE_OFF' }
        if ($radio.State.ToString() -ne 'On') { throw 'SHELLY_BLE_OFF' }
        $adapter = Get-DefaultAdapter
    }
    if ($null -eq $adapter) { throw 'SHELLY_BLE_NO_ADAPTER' }
    if (-not $adapter.IsLowEnergySupported) { throw 'SHELLY_BLE_NO_LE' }

    if ($Mode -eq 'scan') {
        if ($null -ne $radio -and $radio.State.ToString() -ne 'On') {
            throw 'SHELLY_BLE_OFF'
        }
        $null = [Windows.Devices.Bluetooth.Advertisement.BluetoothLEAdvertisementWatcher, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
        $watcher = New-Object Windows.Devices.Bluetooth.Advertisement.BluetoothLEAdvertisementWatcher
        $watcher.ScanningMode = 'Active'
        $devices = @{}
        $models = @{
            1 = @('Shelly BLU Button1', 'SBBT-002C'); 2 = @('Shelly BLU Door/Window', 'SBDW-002C')
            3 = @('Shelly BLU H&T', 'SBHT-003C'); 5 = @('Shelly BLU Motion', 'SBMO-003Z')
            6 = @('Shelly BLU Wall Switch 4', 'SBBT-004CEU'); 7 = @('Shelly BLU RC Button 4', 'SBBT-004CUS')
            8 = @('Shelly BLU TRV', 'SBTR-001AEU'); 9 = @('Shelly BLU Remote', 'SBRC-005B')
            11 = @('Shelly BLU Weather Station', 'SBWS-90CM'); 12 = @('Shelly BLU H&T Display ZB', 'SBHT-103C')
        }
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

public sealed class AdvertisementReceiver : IDisposable
{
    private readonly object watcher;
    private readonly EventInfo received;
    private readonly Delegate handler;
    private readonly object token;
    private readonly ConcurrentQueue<object> queue = new ConcurrentQueue<object>();

    public AdvertisementReceiver(object watcher, string eventName)
    {
        this.watcher = watcher;
        received = watcher.GetType().GetEvent(eventName);
        var parameters = received.EventHandlerType.GetMethod("Invoke").GetParameters();
        var sender = Expression.Parameter(parameters[0].ParameterType);
        var args = Expression.Parameter(parameters[1].ParameterType);
        var enqueue = Expression.Call(Expression.Constant(queue), queue.GetType().GetMethod("Enqueue"),
            Expression.Convert(args, typeof(object)));
        handler = Expression.Lambda(received.EventHandlerType, enqueue, sender, args).Compile();
        token = received.GetAddMethod().Invoke(watcher, new object[] { handler });
    }

    public object Next()
    {
        object item;
        return queue.TryDequeue(out item) ? item : null;
    }

    public void Dispose()
    {
        received.GetRemoveMethod().Invoke(watcher, new object[] { token ?? handler });
    }
}
'@
        $receiver = New-Object AdvertisementReceiver($watcher, 'Received')
        $stopped = New-Object AdvertisementReceiver($watcher, 'Stopped')
        try {
            $watcher.Start()
            $end = [DateTime]::UtcNow.AddSeconds(6)
            while ([DateTime]::UtcNow -lt $end) {
                if ($watcher.Status.ToString() -ne 'Started') {
                    $failure = $stopped.Next()
                    for ($attempt = 0; $null -eq $failure -and $attempt -lt 8; $attempt++) {
                        Start-Sleep -Milliseconds 50
                        $failure = $stopped.Next()
                    }
                    switch ([string]$failure.Error) {
                        'DisabledByUser' { throw 'SHELLY_BLE_SCAN_DENIED' }
                        'DisabledByPolicy' { throw 'SHELLY_BLE_SCAN_POLICY' }
                        'ConsentRequired' { throw 'SHELLY_BLE_SCAN_DENIED' }
                        'RadioNotAvailable' { throw 'SHELLY_BLE_OFF' }
                        'ResourceInUse' { throw 'SHELLY_BLE_SCAN_BUSY' }
                        default { throw 'SHELLY_BLE_SCAN_FAILED' }
                    }
                }
                $event = $receiver.Next()
                if ($null -eq $event) { Start-Sleep -Milliseconds 50; continue }
                $advertisement = $event.Advertisement
                $name = $advertisement.LocalName
                $rpc = $advertisement.ServiceUuids -contains $rpcService
                $blu = $advertisement.ServiceUuids -contains $bluService
                $rpcDisabled = $false
                $model = $null
                foreach ($data in $advertisement.ManufacturerData) {
                    if ($data.CompanyId -ne 0x0BA9) { continue }
                    $blu = $true
                    $bytes = Read-Buffer $data.Data
                    for ($offset = 0; $offset -lt $bytes.Length;) {
                        $block = $bytes[$offset++]
                        if ($block -eq 1 -and $offset + 2 -le $bytes.Length) {
                            if (($bytes[$offset] -band 4) -ne 0) { $rpc = $true } else { $rpcDisabled = $true }
                            $offset += 2
                        } elseif ($block -eq 10 -and $offset + 6 -le $bytes.Length) { $offset += 6 }
                        elseif ($block -eq 11 -and $offset + 2 -le $bytes.Length) {
                            $model = $models[[int][BitConverter]::ToUInt16($bytes, $offset)]
                            $offset += 2
                        }
                        else { break }
                    }
                }
                $addressType = 'Unspecified'
                if ($null -ne $event.BluetoothAddressType) {
                    $addressType = $event.BluetoothAddressType.ToString()
                }
                $key = '{0:X12}/{1}' -f $event.BluetoothAddress, $addressType
                if (-not $rpc -and -not $blu -and $name -notlike 'shelly*' -and -not $devices.ContainsKey($key)) { continue }
                if (-not $devices.ContainsKey($key)) {
                    $devices[$key] = @{ address = $key; name = 'Shelly BLE'; model = $null; rpc = $false; explicitRpc = $false; disabled = $false }
                }
                $entry = $devices[$key]
                if ($name) { $entry.name = $name }
                if ($model) {
                    if ($entry.name -eq 'Shelly BLE') { $entry.name = $model[0] }
                    $entry.model = $model[1]
                }
                $entry.explicitRpc = $entry.explicitRpc -or $rpc
                $entry.disabled = $entry.disabled -or $rpcDisabled
                $entry.rpc = $entry.explicitRpc -or (-not $entry.disabled -and -not $entry.model -and $entry.name -like 'shelly*' -and
                    $entry.name -notmatch '^Shelly[ _-]*BLU(?:[ _-]|Button|Door|Motion|HT|TRV|RC|Wall|Remote|Weather|Gateway|$)' -and
                    $entry.name -ne 'Shelly BLE')
            }
        } finally {
            $watcher.Stop()
            $receiver.Dispose()
            $stopped.Dispose()
        }
        [Console]::WriteLine((ConvertTo-Json -InputObject @($devices.Values) -Compress))
        exit 0
    }

    $parts = $Address.Split('/')
    $numericAddress = [Convert]::ToUInt64($parts[0], 16)
    $addressType = [Windows.Devices.Bluetooth.BluetoothAddressType]$parts[1]
    $connection = if ($addressType.ToString() -eq 'Unspecified') {
        [Windows.Devices.Bluetooth.BluetoothLEDevice]::FromBluetoothAddressAsync($numericAddress)
    } else {
        [Windows.Devices.Bluetooth.BluetoothLEDevice]::FromBluetoothAddressAsync($numericAddress, $addressType)
    }
    $device = Wait-WinRt $connection ([Windows.Devices.Bluetooth.BluetoothLEDevice])
    if ($null -eq $device) { throw 'Bluetooth device is out of range. Scan again.' }
    try {
        if ($Mode -eq 'pair') {
            if (-not $device.DeviceInformation.Pairing.IsPaired) {
                $result = Wait-WinRt ($device.DeviceInformation.Pairing.PairAsync()) ([Windows.Devices.Enumeration.DevicePairingResult])
                if ($result.Status.ToString() -notin @('Paired', 'AlreadyPaired')) {
                    throw "Bluetooth pairing failed ($($result.Status)). Enable pairing mode on the Shelly and try again."
                }
            }
            [Console]::WriteLine('null')
            exit 0
        }

        $null = [Windows.Devices.Bluetooth.BluetoothCacheMode, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
        $null = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattDeviceServicesResult, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
        $null = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristicsResult, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
        $null = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattReadResult, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
        $null = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattWriteResult, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
        $uncached = [Windows.Devices.Bluetooth.BluetoothCacheMode]::Uncached
        $services = Wait-WinRt ($device.GetGattServicesAsync($uncached)) ([Windows.Devices.Bluetooth.GenericAttributeProfile.GattDeviceServicesResult])
        $service = @($services.Services | Where-Object Uuid -eq $rpcService)[0]
        if ($services.Status.ToString() -ne 'Success' -or $null -eq $service) {
            throw 'Shelly BLE RPC service is unavailable. Check range, RPC over Bluetooth, and pairing.'
        }
        try {
            function Find-Characteristic([Guid]$Uuid) {
                $result = Wait-WinRt ($service.GetCharacteristicsForUuidAsync($Uuid, $uncached)) ([Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristicsResult])
                if ($result.Status.ToString() -ne 'Success' -or $result.Characteristics.Count -eq 0) { throw 'Missing Shelly BLE RPC characteristic.' }
                return @($result.Characteristics)[0]
            }
            # Use reflection for the outgoing IBuffer as well as for received buffers.
            $null = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristic, Windows.Devices.Bluetooth, ContentType=WindowsRuntime]
            $writeValue = [Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristic].GetMethods() |
                Where-Object { $_.Name -eq 'WriteValueWithResultAsync' -and $_.GetParameters().Length -eq 1 } | Select-Object -First 1
            function Write-Characteristic($Characteristic, [byte[]]$Bytes) {
                $writer = New-Object Windows.Storage.Streams.DataWriter
                try {
                    $writer.WriteBytes($Bytes)
                    $operation = $writeValue.Invoke($Characteristic, @($writer.DetachBuffer()))
                    $result = Wait-WinRt $operation ([Windows.Devices.Bluetooth.GenericAttributeProfile.GattWriteResult])
                    if ($result.Status.ToString() -ne 'Success') { throw "Bluetooth write failed ($($result.Status)). Check pairing." }
                } finally { $writer.Dispose() }
            }
            function Read-Characteristic($Characteristic) {
                $result = Wait-WinRt ($Characteristic.ReadValueAsync($uncached)) ([Windows.Devices.Bluetooth.GenericAttributeProfile.GattReadResult])
                if ($result.Status.ToString() -ne 'Success') { throw "Bluetooth read failed ($($result.Status)). Check pairing." }
                return ,(Read-Buffer $result.Value)
            }

            $tx = Find-Characteristic '5f6d4f53-5f52-5043-5f74-785f63746c5f'
            $rx = Find-Characteristic '5f6d4f53-5f52-5043-5f72-785f63746c5f'
            $data = Find-Characteristic '5f6d4f53-5f52-5043-5f64-6174615f5f5f'
            $request = [Convert]::FromBase64String([Console]::ReadLine())
            $requestId = (ConvertFrom-Json ([Text.Encoding]::UTF8.GetString($request))).id
            $length = [BitConverter]::GetBytes([Net.IPAddress]::HostToNetworkOrder([int]$request.Length))
            Write-Characteristic $tx $length
            $session = $service.Session
            $chunkSize = [Math]::Max(20, [int]$session.MaxPduSize - 3)
            for ($offset = 0; $offset -lt $request.Length; $offset += $chunkSize) {
                $end = [Math]::Min($offset + $chunkSize, $request.Length) - 1
                Write-Characteristic $data ($request[$offset..$end])
            }

            while ([DateTime]::UtcNow -lt $deadline) {
                $size = Read-Characteristic $rx
                if ($size.Length -ne 4) { throw 'Invalid Shelly Bluetooth response header.' }
                $count = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($size, 0))
                if ($count -eq 0) { Start-Sleep -Milliseconds 100; continue }
                if ($count -lt 0 -or $count -gt 262144) { throw 'Invalid Shelly Bluetooth response length.' }
                $buffer = New-Object System.IO.MemoryStream
                try {
                    while ($buffer.Length -lt $count) {
                        $chunk = Read-Characteristic $data
                        if ($chunk.Length -eq 0) { throw 'Incomplete Shelly Bluetooth response.' }
                        $buffer.Write($chunk, 0, $chunk.Length)
                    }
                    if ($buffer.Length -ne $count) { throw 'Invalid Shelly Bluetooth frame size.' }
                    $response = [Text.Encoding]::UTF8.GetString($buffer.ToArray())
                    if ((ConvertFrom-Json $response).id -eq $requestId) {
                        [Console]::WriteLine($response)
                        exit 0
                    }
                } finally { $buffer.Dispose() }
            }
            throw 'No Bluetooth RPC response from the Shelly device.'
        } finally { $service.Dispose() }
    } finally { $device.Dispose() }
} catch {
    [Console]::Error.WriteLine($_.Exception.GetBaseException().Message)
    exit 1
}
