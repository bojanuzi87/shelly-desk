using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal sealed class BluetoothTransportException(string message) : Exception(message);

internal static class Bluetooth
{
    public static async Task<ShellyDevice[]> ScanAsync(CancellationToken token)
    {
        var result = await RunAsync("scan", "", null, 15, token);
        return (result as JsonArray ?? []).Select(item =>
            new ShellyDevice(item.Str("address")!, item.Str("name") ?? "Shelly BLE", item.Bool("rpc") == true,
                advertisedModel: item.Str("model")) { Online = true })
            .OrderBy(item => item.Name).ToArray();
    }

    public static async Task PairAsync(string address, CancellationToken token) =>
        await RunAsync("pair", address, null, 35, token);

    public static async Task<JsonNode?> CallAsync(string address, string method, object? parameters,
        NetworkCredential? credential, int seconds, CancellationToken token)
    {
        var id = Random.Shared.Next(1, int.MaxValue);
        var request = new Dictionary<string, object>
        {
            ["id"] = id, ["src"] = "shellydesk", ["method"] = method, ["params"] = parameters ?? new { }
        };
        var frame = await RunAsync("rpc", address, request, seconds + 7, token);
        if (frame.At("error").Number("code") == 401 && credential is not null &&
            frame.At("error").Str("message") is string message)
        {
            request["auth"] = RpcDigest.Create(message, credential);
            frame = await RunAsync("rpc", address, request, seconds + 7, token);
        }
        return ShellyDevice.ReadRpcResult(frame, id);
    }

    private static async Task<JsonNode?> RunAsync(string mode, string address, object? payload, int seconds, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var linux = OperatingSystem.IsLinux();
        var start = new ProcessStartInfo(linux ? "/usr/bin/python3" :
            Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false, CreateNoWindow = true
        };
        var timeout = Math.Max(5, seconds - 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string[] arguments = linux
            ? [Path.Combine(AppContext.BaseDirectory, "shelly_ble.py"), mode, address, timeout]
            : ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
               "-File", Path.Combine(AppContext.BaseDirectory, "Bluetooth.ps1"), "-Mode", mode,
               "-Address", address, "-TimeoutSeconds", timeout];
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        if (linux && !File.Exists(start.FileName))
            throw new BluetoothTransportException(Lang.T("Linux Bluetooth zahteva Python 3, Python D-Bus i BlueZ."));
        using var process = Process.Start(start) ?? throw new DeskOperationException(Lang.T("Bluetooth pomoćni proces nije pokrenut."));
        using var stop = limit.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
        });
        var output = process.StandardOutput.ReadToEndAsync(limit.Token);
        var error = process.StandardError.ReadToEndAsync(limit.Token);
        if (payload is not null)
            await process.StandardInput.WriteLineAsync(Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(payload)));
        process.StandardInput.Close();
        await process.WaitForExitAsync(limit.Token);
        var stdout = (await output).Trim();
        var stderr = (await error).Trim();
        if (process.ExitCode != 0)
            throw new BluetoothTransportException(stderr switch
            {
                "SHELLY_LINUX_BLE_SETUP" => Lang.T("Linux Bluetooth zahteva Python 3, Python D-Bus i BlueZ."),
                "SHELLY_LINUX_BLE_NO_ADAPTER" => Lang.T("Linux nije pronašao Bluetooth adapter."),
                "SHELLY_LINUX_BLE_OFF" => Lang.T("Bluetooth je isključen ili nema dozvolu. Proveri Bluetooth podešavanja i režim rada u avionu."),
                "SHELLY_BLE_NO_ADAPTER" => Lang.T("Windows nije pronašao Bluetooth adapter. Proverite da li je adapter priključen i ima li instaliran drajver."),
                "SHELLY_BLE_NO_LE" => Lang.T("Bluetooth adapter je pronađen, ali ne podržava Bluetooth Low Energy (BLE)."),
                "SHELLY_BLE_OFF" => Lang.T("Bluetooth je isključen. Pokrenite pretragu za pokušaj uključivanja ili ga uključite u Windows podešavanjima."),
                "SHELLY_BLE_DISABLED" => Lang.T("Windows je onemogućio Bluetooth. Proverite režim rada u avionu i Bluetooth podešavanja."),
                "SHELLY_BLE_SCAN_FAILED" => Lang.T("Windows je prekinuo Bluetooth pretragu. Proverite da li je Bluetooth uključen i dostupan."),
                "SHELLY_BLE_SCAN_DENIED" => Lang.T("Windows nije dozvolio Bluetooth pretragu. Proverite dozvole za Bluetooth i obližnje uređaje."),
                "SHELLY_BLE_SCAN_POLICY" => Lang.T("Windows pravila na ovom računaru blokiraju Bluetooth pretragu."),
                "SHELLY_BLE_SCAN_BUSY" => Lang.T("Bluetooth pretraga je zauzeta. Zatvorite drugu pretragu i pokušajte ponovo."),
                "Bluetooth operation timed out." or "No Bluetooth RPC response from the Shelly device." =>
                    Lang.T("Isteklo je vreme za odgovor Bluetooth uređaja."),
                "Bluetooth device is out of range. Scan again." => Lang.T("Uređaj je van dometa. Približite se uređaju i ponovite pretragu."),
                "Shelly BLE RPC service is unavailable. Check range, RPC over Bluetooth, and pairing." =>
                    Lang.T("Shelly Bluetooth komande nisu dostupne. Proverite domet, podršku za Bluetooth RPC i uparivanje."),
                _ when stderr.StartsWith("Bluetooth pairing failed", StringComparison.Ordinal) =>
                    Lang.T("Bluetooth uparivanje nije uspelo. Uključite režim uparivanja na uređaju i pokušajte ponovo."),
                _ => Lang.T("Bluetooth radnja nije uspela. Proverite adapter i vezu sa uređajem.")
            });
        return JsonNode.Parse(stdout);
    }
}
