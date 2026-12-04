using System.Globalization;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ShellyDesk;

internal sealed record DeviceInfo(string Id, string Mac, string? AssignedName, string Model, string? Product, int Generation, string Firmware, bool Locked);
internal sealed record Channel(string Kind, int Id, string Name, string? Endpoint, bool? On, int? Level, string? LevelParameter, string Details);
internal sealed record FirmwareOffer(string Label, string ExpectedVersion, int? StepsRemaining = null);

internal static class Json
{
    public static JsonNode? At(this JsonNode? node, string key) => (node as JsonObject)?[key];
    public static string? Str(this JsonNode? node, string key) =>
        node.At(key) is JsonValue value && value.TryGetValue<string>(out var result) ? result : null;
    public static bool? Bool(this JsonNode? node, string key) =>
        node.At(key) is JsonValue value && value.TryGetValue<bool>(out var result) ? result : null;
    public static double? Number(this JsonNode? node, string key) =>
        node.At(key) is JsonValue value && value.TryGetValue<double>(out var result) && double.IsFinite(result) ? result : null;
    public static int? Percent(this JsonNode? node, string key) =>
        node.Number(key) is double value && value >= 0 && value <= 100 ? (int)value : null;
}

internal sealed class LoginException() : Exception(Lang.T("Potrebni su ispravni podaci za prijavu."));

internal sealed partial class ShellyDevice(string address, string? bluetoothName = null, bool bluetoothRpc = true,
    string? hostName = null, string? advertisedModel = null)
    : INotifyPropertyChanged
{
    public string Address { get; private set; } = address;
    private CloudClient? cloud;
    public bool IsCloud => cloud is not null;
    public bool IsBluetooth => bluetoothName is not null;
    public bool CanControl => !IsBluetooth || bluetoothRpc;
    public DeviceInfo? Info { get; private set; }
    private string? ProductName => DeviceModels.DisplayName(Info, bluetoothName ?? hostName);
    public string Name => Info?.AssignedName ?? ProductName ?? hostName ?? bluetoothName ?? Info?.Id ?? Address;
    public string ModelLabel => ProductName ?? (Info is { Generation: > 0 } info ? $"Shelly · Gen {info.Generation}" : advertisedModel ?? Subtitle);
    public string? ModelImage => DeviceModels.ImagePath(ProductName);
    public string ModelIcon => DeviceModels.IconPath(DeviceModels.IconType(ProductName) ?? observedIcon);
    public bool ShowModelInList => !string.Equals(Name, ModelLabel, StringComparison.OrdinalIgnoreCase);
    public string Subtitle => IsCloud ? "Shelly Cloud" : IsBluetooth
        ? $"Bluetooth · {(CanControl ? "BLE RPC" : Lang.T("oglas uređaja"))}"
        : Lang.T("Lokalna mreža");
    public string ListConnection => IsCloud ? "Cloud" : IsBluetooth ? "Bluetooth"
        : LanIp ?? (NormalizeAddress(Address) is { HostNameType: not UriHostNameType.IPv6 } endpoint
            ? endpoint.Host : Lang.T("IPv4 adresa nije dostupna"));
    public Uri? LocalWebAddress => IsCloud || IsBluetooth ? null :
        NormalizeAddress(LanIp ?? Address) is { HostNameType: not UriHostNameType.IPv6 } endpoint ? endpoint : null;
    internal bool NeedsIpv4Recovery => !IsCloud && !IsBluetooth &&
        NormalizeAddress(Address).HostNameType == UriHostNameType.IPv6;

    internal Uri? RememberedLanHostname
    {
        get
        {
            var name = (hostName ?? Info?.Id)?.TrimEnd('.');
            if (string.IsNullOrEmpty(name) || !name.StartsWith("shelly", StringComparison.OrdinalIgnoreCase) ||
                Uri.CheckHostName(name) != UriHostNameType.Dns) return null;
            if (!name.Contains('.')) name += ".local";
            if (!name.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) return null;
            return new UriBuilder(NormalizeAddress(Address)) { Host = name }.Uri;
        }
    }
    public string? LanIp { get; private set; }
    public string TransportKey => IsCloud ? "cloud" : IsBluetooth ? "bluetooth" : "lan";
    public string ConnectionGroup => IsCloud ? "Cloud" : IsBluetooth ? "Bluetooth" : Lang.T("Lokalna mreža");
    public int ConnectionGroupOrder => IsCloud ? 1 : IsBluetooth ? 2 : 0;
    public bool Favorite { get; private set; }
    public bool NeedsName => CanConfigure && Info is { Locked: false, AssignedName: null };
    private bool? online;
    public bool? Online
    {
        get => online;
        set
        {
            if (value.HasValue)
            {
                LastCheck = DateTimeOffset.UtcNow;
                LastCheckResult = value;
                LastCheckReason = null;
                if (value == true) LastSeen = LastCheck;
            }
            if (online == value) return;
            online = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOffline)));
        }
    }
    public bool IsOffline => Online == false;
    public DateTimeOffset? LastSeen { get; private set; }
    public DateTimeOffset? LastCheck { get; private set; }
    public bool? LastCheckResult { get; private set; }
    public string? LastCheckReason { get; set; }
    public bool? CloudConnected { get; private set; }
    public bool? CloudEnabled { get; private set; }
    public bool? RestartRequired { get; private set; }
    public string SceneKey => IsCloud ? Address : (Info?.Mac ?? Address).Replace(":", "").Replace("-", "").ToUpperInvariant();
    public string? AvailableFirmware { get; private set; }
    public string? AvailableFirmwareLabel => AvailableFirmware is { } version ? Lang.F($"Novi firmver · {version}") : null;
    public NetworkCredential? Credential { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    private bool nameRead;
    private string? observedIcon;

    public void ShowFirmware(string? version)
    {
        AvailableFirmware = version;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailableFirmware)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AvailableFirmwareLabel)));
    }

    public static ShellyDevice Cloud(string id, CloudClient client) => new(id) { cloud = client };

    public SavedDevice Snapshot() => new(TransportKey, Address, bluetoothName, hostName, advertisedModel, bluetoothRpc, Info,
        Favorite, LanIp, observedIcon, LastSeen, LastCheck, LastCheckResult, LastCheckReason);

    public static ShellyDevice Restore(SavedDevice saved, CloudClient client)
    {
        var device = saved.Transport == "cloud" ? Cloud(saved.Address, client)
            : new(saved.Address, saved.Transport == "bluetooth" ? saved.AdvertisedName ?? "Shelly BLE" : null,
                saved.BluetoothRpc, saved.HostName, saved.AdvertisedModel);
        device.Info = saved.Info;
        device.LanIp = Ipv4Address(saved.LanIp);
        if (saved.Transport == "lan" && device.LanIp is { } knownIpv4 &&
            NormalizeAddress(saved.Address) is { HostNameType: UriHostNameType.IPv6 } oldAddress)
            device.Address = new UriBuilder(oldAddress) { Host = knownIpv4 }.Uri.AbsoluteUri;
        device.observedIcon = saved.ObservedIcon;
        device.LastSeen = saved.LastSeen;
        device.LastCheck = saved.LastCheck;
        device.LastCheckResult = saved.LastResult;
        device.LastCheckReason = saved.LastCheckReason;
        device.SetFavorite(saved.Favorite);
        return device;
    }

    public void SetFavorite(bool favorite)
    {
        Favorite = favorite;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public static Uri NormalizeAddress(string input)
    {
        input = input.Trim();
        if (!input.Contains("://", StringComparison.Ordinal)) input = $"http://{input}";
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo != "" || uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "" ||
            uri.HostNameType == UriHostNameType.Unknown)
            throw new DeskInputException(Lang.T("Unesite IP adresu ili naziv uređaja, npr. 192.168.1.40 ili shellyplus1.local."));
        return uri;
    }

    public static Uri NormalizeIpv4Endpoint(string value)
    {
        if (IPAddress.TryParse(value.Trim(), out var literal) && literal.AddressFamily == AddressFamily.InterNetworkV6)
            throw Ipv6Disabled();
        var uri = NormalizeAddress(value);
        if (uri.HostNameType == UriHostNameType.IPv6)
            throw Ipv6Disabled();
        return uri;
    }

    private static DeskInputException Ipv6Disabled() =>
        new(Lang.T("IPv6 je isključen u Shelly Desk-u. Unesi IPv4 adresu ili naziv uređaja."));

    internal static string? Ipv4Address(string? value) =>
        IPAddress.TryParse(value, out var address) && address.AddressFamily == AddressFamily.InterNetwork &&
        !address.Equals(IPAddress.Any) ? address.ToString() : null;

    public async Task<DeviceInfo> IdentifyAsync(CancellationToken token, bool probe = false)
    {
        if (IsCloud)
        {
            await StatusAsync(token);
            return Info!;
        }
        var data = IsBluetooth
            ? await RpcAsync("Shelly.GetDeviceInfo", null, token)
            : await HttpAsync("shelly", null, token, probe ? 3 : 8);
        var model = data.Str("model") ?? data.Str("type");
        var mac = data.Str("mac");
        var id = data.Str("id") ?? mac;
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(mac) ||
            !Regex.IsMatch(mac, @"^(?:[0-9a-fA-F]{2}[:-]?){5}[0-9a-fA-F]{2}$") ||
            (data.Number("gen") is null && (data.Str("fw") is null || !model.StartsWith("SH", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException(Lang.T("Na ovoj adresi nije prepoznat Shelly uređaj."));
        if (Info is { } previous && !string.Equals(previous.Mac, mac, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Lang.T("Na ovoj adresi sada odgovara drugi Shelly uređaj. Pretražite uređaje ponovo."));
        SetInfo(new(id!, mac, CleanName(data.Str("name")) ?? Info?.AssignedName,
            model, CleanName(data.Str("app")), (int)(data.Number("gen") ?? 1), data.Str("ver") ?? data.Str("fw") ?? Lang.T("Nepoznato"),
            data.Bool("auth_en") ?? data.Bool("auth") ?? false));
        return Info!;
    }

    public async Task ReadNameAsync(CancellationToken token, bool probe = false)
    {
        if (IsCloud || Info is not { } info) return;
        var config = info.Generation == 1
            ? await HttpAsync("settings", null, token, probe ? 3 : 8)
            : await RpcAsync("Sys.GetConfig", null, token, probe ? 3 : 12);
        var assignedName = info.Generation == 1 ? config.Str("name") : config.At("device").Str("name");
        if (info.Generation == 1) CloudEnabled = config.At("cloud").Bool("enabled");
        var configuredId = info.Generation == 1 ? config.At("device").Str("hostname") : null;
        nameRead = true;
        SetInfo(info with { AssignedName = CleanName(assignedName), Id = CleanName(configuredId) ?? info.Id });
    }

    public void ApplyDiscoveryInfo(ShellyDevice discovered)
    {
        if (discovered.Info is not { } latest) return;
        if (!discovered.nameRead && Info is { } known)
            latest = latest with { AssignedName = latest.AssignedName ?? known.AssignedName, Id = known.Id };
        nameRead |= discovered.nameRead;
        observedIcon = discovered.observedIcon ?? observedIcon;
        Wifi = discovered.Wifi ?? Wifi;
        if (discovered.SystemStatus is { } system && (SystemStatus is null || system.ReadAt > SystemStatus.ReadAt))
            SystemStatus = system;
        LanIp = discovered.LanIp ?? LanIp;
        CloudEnabled = discovered.CloudEnabled ?? CloudEnabled;
        SetInfo(latest);
    }

    internal bool TryRecoverLanAddress(ShellyDevice discovered)
    {
        if (IsCloud || IsBluetooth || discovered.IsCloud || discovered.IsBluetooth || discovered.NeedsIpv4Recovery ||
            discovered.Online != true || Info is not { Mac: { Length: > 0 } mac } ||
            discovered.Info is not { Mac: { Length: > 0 } candidateMac } ||
            !string.Equals(mac.Replace(":", "").Replace("-", ""), candidateMac.Replace(":", "").Replace("-", ""),
                StringComparison.OrdinalIgnoreCase)) return false;
        Address = discovered.Address;
        LanIp = Ipv4Address(discovered.LanIp) ?? Ipv4Address(NormalizeIpv4Endpoint(Address).Host);
        ApplyDiscoveryInfo(discovered);
        Online = true;
        return true;
    }

    private static string? CleanName(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void SetInfo(DeviceInfo info)
    {
        Info = info;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    public async Task<JsonNode?> StatusAsync(CancellationToken token)
    {
        if (cloud is null)
        {
            var local = Info?.Generation == 1 ? await HttpAsync("status", null, token) : await RpcAsync("Shelly.GetStatus", null, token);
            Online = local is JsonObject;
            SystemStatus = SystemDiagnostics.FromStatus(local) ?? SystemStatus;
            UpdateObservedIcon(local);
            CloudConnected = local.At("cloud").Bool("connected");
            if (CloudConnected == true) CloudEnabled = true;
            RestartRequired = local.At("sys").Bool("restart_required") ?? local.Bool("restart_required");
            Wifi = ConnectionFrom(local.At(Info?.Generation == 1 ? "wifi_sta" : "wifi"), Info?.Generation == 1);
            if (IsBluetooth && Wifi.HasIp) LanIp = Wifi.Ip;
            if (!IsBluetooth)
            {
                var actual = NormalizeAddress(Address).Host;
                LanIp = Ipv4Address(actual) ?? Ipv4Address(local.At("eth").Str("ip")) ?? Wifi?.Ip ?? LanIp;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ListConnection)));
            }
            return local;
        }

        return ApplyCloudState(await cloud.ReadAsync(Address, token));
    }

    public Task<JsonNode?> ReadActivityStatusAsync(CancellationToken token) =>
        Info?.Generation == 1 ? HttpAsync("status", null, token, 3) : RpcAsync("Shelly.GetStatus", null, token, 3);

    public JsonNode ApplyCloudState(JsonObject entry)
    {
        var status = entry.At("status");
        var settings = entry.At("settings");
        var system = settings.At("sys").At("device");
        var generation = entry.Str("gen");
        var gen = generation is { Length: > 1 } && generation[0] == 'G' && int.TryParse(generation[1..], out var number)
            ? number : Info?.Generation ?? 0;
        var type = entry.Str("code") ?? entry.Str("type") ?? Info?.Model ?? "Shelly";
        var mac = status.At("sys").Str("mac") ?? status.Str("mac") ?? system.Str("mac") ?? Info?.Mac ?? Address.ToUpperInvariant();
        var name = system is JsonObject sys && sys.ContainsKey("name") ? CleanName(system.Str("name"))
            : CleanName(settings.Str("name") ?? entry.Str("name")) ?? Info?.AssignedName;
        var firmware = settings.At("device").Str("fw") ?? settings.Str("fw") ?? system.Str("fw_id") ??
            status.At("update").Str("old_version") ?? Info?.Firmware ?? Lang.T("Nepoznato");
        Online = entry.Number("online") is double online ? online == 1 : entry.Bool("online");
        if (Online == true) SystemStatus = SystemDiagnostics.FromStatus(status) ?? SystemStatus;
        CloudConnected = Online;
        CloudEnabled = settings.At("cloud").Bool("enable") ?? settings.At("cloud").Bool("enabled");
        RestartRequired = status.At("sys").Bool("restart_required") ?? status.Bool("restart_required");
        Wifi = Online == true ? ConnectionFrom(status.At(gen == 1 ? "wifi_sta" : "wifi"), gen == 1) : null;
        if (Wifi?.HasIp == true) LanIp = Wifi.Ip;
        SetInfo(new(Address, mac, name, type, Info?.Product, gen, firmware, false));
        UpdateObservedIcon(status);
        return status ?? new JsonObject();
    }

    public async Task ReadCloudSettingAsync(CancellationToken token)
    {
        if (IsCloud || Info is not { Generation: >= 2 } || CloudConnected == true) return;
        CloudEnabled = (await RpcAsync("Cloud.GetConfig", null, token, 3)).Bool("enable");
    }

    private void UpdateObservedIcon(JsonNode? status)
    {
        if (DeviceModels.StatusIconType(status) is not { } type || observedIcon == type) return;
        observedIcon = type;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ModelIcon)));
    }

    public async Task<FirmwareOffer?> CheckFirmwareAsync(CancellationToken token)
    {
        if (Info?.Generation == 1)
        {
            try
            {
                var check = await HttpAsync("ota/check", null, token, 25);
                if (check.Str("status") == "running") await Task.Delay(TimeSpan.FromSeconds(2), token);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
            var ota = await HttpAsync("ota", null, token);
            var next = ota.Str("new_version");
            return ota.Bool("has_update") == true && ota.Str("status") != "updating" &&
                   !string.IsNullOrEmpty(next) && next != Info.Firmware && next != ota.Str("old_version")
                ? new(next, next) : null;
        }

        var result = await RpcAsync("Shelly.CheckForUpdate", null, token, 35);
        var stable = result.At("stable");
        var version = stable.Str("version");
        if (string.IsNullOrWhiteSpace(version) || !IsNewerVersion(version, Info?.Firmware)) return null;
        var stage = await TryReadFirmwareStageAsync(token);
        return new(version, version, stage?.Version == version ? stage.StepsRemaining : null);
    }

    public async Task<FirmwareOffer?> CheckCloudFirmwareAsync(CancellationToken token)
    {
        var state = await StatusAsync(token);
        if (Online != true) return null;
        var stage = FirmwareStage.FromSystemStatus(state.At("sys"));
        var version = stage.Version;
        if (version is not null && IsNewerVersion(version, Info?.Firmware)) return new(version, version, stage.StepsRemaining);
        var update = state.At("update");
        var gen1Version = update.Str("new_version");
        return update.Bool("has_update") == true && gen1Version is not null && gen1Version != Info?.Firmware
            ? new(gen1Version, gen1Version) : null;
    }

    private static bool IsNewerVersion(string candidate, string? installed)
    {
        if (candidate == installed) return false;
        var next = candidate.Split('-', '+')[0];
        var current = installed?.Split('-', '+')[0];
        if (!Version.TryParse(next, out var newer) || !Version.TryParse(current, out var older)) return true;
        return newer > older || (newer == older && installed!.Contains('-') && !candidate.Contains('-'));
    }

    public async Task StartFirmwareAsync(CancellationToken token)
    {
        if (Info?.Generation == 1)
        {
            var response = await HttpAsync("ota?update=1", null, token, 20);
            if (response.Str("status") is "error" or "failed" or "unknown")
                throw new DeskOperationException(Lang.T("Uređaj je odbio nadogradnju firmvera."));
            return;
        }
        await RpcAsync("Shelly.Update", new { stage = "stable" }, token, 20);
    }

    public async Task<FirmwareStage?> TryReadFirmwareStageAsync(CancellationToken token)
    {
        if (IsCloud || Info is not { Generation: > 1 }) return null;
        try { return FirmwareStage.FromSystemStatus(await RpcAsync("Sys.GetStatus", null, token, 3)); }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is HttpRequestException or IOException or BluetoothTransportException or JsonException or LoginException or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    public async Task<bool> IsGen1UpdatingAsync(CancellationToken token) =>
        Info?.Generation == 1 && (await HttpAsync("ota", null, token, 4)).Str("status") == "updating";

    public Task<JsonNode?> RebootAsync(CancellationToken token) =>
        Info?.Generation == 1 ? HttpAsync("reboot", null, token) : RpcAsync("Shelly.Reboot", null, token);

    public Task<JsonNode?> ControlAsync(Channel channel, string action, int? value, CancellationToken token)
    {
        if (cloud is not null)
        {
            if (Online != true) throw new DeskOperationException(Lang.T("Uređaj trenutno nije dostupan preko Shelly Cloud-a."));
            return cloud.ControlAsync(Address, channel, action, value, token);
        }
        if (channel.Endpoint is string path)
        {
            var query = action switch
            {
                "on" => "turn=on",
                "off" => "turn=off",
                "level" when channel.Kind == "cover" => $"go=to_pos&roller_pos={value}",
                "level" => $"{channel.LevelParameter}={value}",
                _ => $"go={action}"
            };
            return HttpAsync($"{path}?{query}", null, token);
        }

        if (channel.Kind == "cover")
        {
            var method = action == "level" ? "GoToPosition" : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(action);
            object args = action == "level" ? new { id = channel.Id, pos = value } : new { id = channel.Id };
            return RpcAsync($"Cover.{method}", args, token);
        }

        var component = channel.Kind switch { "rgb" => "RGB", "rgbw" => "RGBW", _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(channel.Kind) };
        object parameters = action == "level"
            ? new { id = channel.Id, brightness = value }
            : new { id = channel.Id, on = action == "on" };
        return RpcAsync($"{component}.Set", parameters, token);
    }

    private async Task<JsonNode?> RpcAsync(string method, object? parameters, CancellationToken token, int seconds = 12)
    {
        if (IsBluetooth) return await Bluetooth.CallAsync(Address, method, parameters, Credential, seconds, token);
        var id = Random.Shared.Next(1, int.MaxValue);
        var frame = await HttpAsync("rpc", new { id, src = "shellydesk", method, @params = parameters ?? new { } }, token, seconds);
        return ReadRpcResult(frame, id);
    }

    internal static JsonNode? ReadRpcResult(JsonNode? frame, int id)
    {
        if (frame.Number("id") != id) throw new InvalidDataException(Lang.T("Uređaj je vratio neočekivan RPC odgovor."));
        if (frame.At("error") is JsonObject error)
        {
            if (error.Number("code") == 401) throw new LoginException();
            throw new DeskOperationException(error.Number("code") is double code
                ? Lang.F($"Uređaj je odbio zahtev (RPC kôd {code:0}).") : Lang.T("Uređaj je vratio grešku na zahtev."));
        }
        if (frame is JsonObject rpc && (rpc.ContainsKey("result") || rpc.ContainsKey("params")))
            return rpc.ContainsKey("result") ? rpc["result"] : rpc["params"];
        throw new InvalidDataException(Lang.T("RPC odgovor ne sadrži rezultat."));
    }

    private static readonly HttpClient Anonymous = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false });

    private async Task<JsonNode?> HttpAsync(string path, object? body, CancellationToken token, int seconds = 8)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        var baseUri = NormalizeIpv4Endpoint(Address);
        var credentials = Credential is null ? null : new CredentialCache();
        credentials?.Add(baseUri, "Basic", Credential!);
        credentials?.Add(baseUri, "Digest", Credential!);
        using var authenticated = credentials is null ? null : new HttpClient(new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, Credentials = credentials
        });
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(baseUri, path));
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await (authenticated ?? Anonymous).SendAsync(request, limit.Token);
        if (path == "shelly" && baseUri.Scheme == "http" && (int)response.StatusCode is >= 300 and < 400 &&
            response.Headers.Location is { IsAbsoluteUri: true, Scheme: "https" } redirect &&
            string.Equals(baseUri.IdnHost, redirect.IdnHost, StringComparison.OrdinalIgnoreCase))
        {
            var secure = new Uri(redirect.GetLeftPart(UriPartial.Authority));
            using var verified = await Anonymous.GetAsync(new Uri(secure, "shelly"), limit.Token);
            verified.EnsureSuccessStatusCode();
            var result = JsonNode.Parse(await verified.Content.ReadAsStringAsync(limit.Token));
            Address = secure.GetLeftPart(UriPartial.Authority);
            return result;
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new LoginException();
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(limit.Token));
    }

    public IReadOnlyList<Channel> Channels(JsonNode? state)
    {
        var channels = new List<Channel>();
        if (IsCloud && Info?.Generation is not (1 or 2 or 3 or 4)) return channels;
        if (Info?.Generation == 1)
        {
            foreach (var (group, kind) in new[] { ("relays", "switch"), ("lights", "light"), ("rollers", "cover") })
            {
                if (state.At(group) is not JsonArray list) continue;
                for (int id = 0; id < list.Count; id++)
                {
                    if (kind == "switch" && state.At("rollers") is JsonArray { Count: > 0 } &&
                        (state.Str("mode") == "roller" || (state.Str("mode") != "relay" && Info?.Model is "SHSW-21" or "SHSW-25")))
                        continue;
                    if (kind == "cover" && state.Str("mode") == "relay") continue;
                    var item = list[id];
                    var path = kind switch
                    {
                        "switch" => "relay",
                        "cover" => "roller",
                        _ when Info?.Model == "SHRGBW2" => item.Str("mode") == "color" || state.Str("mode") == "color" || item.Number("gain") is not null ? "color" : "white",
                        _ => "light"
                    };
                    var level = item.Str("mode") == "color" || path == "color" ? "gain" : "brightness";
                    var meters = state.At("meters") as JsonArray;
                    var power = meters is not null && id < meters.Count && kind == "switch" ? meters[id].Number("power") : null;
                    channels.Add(MakeChannel(kind, id, $"{path}/{id}", item, "ison",
                        kind == "cover" ? "current_pos" : level, power));
                }
            }
        }
        else if (state is JsonObject components)
        {
            foreach (var pair in components)
            {
                var parts = pair.Key.Split(':', 2);
                if (parts.Length != 2 || !int.TryParse(parts[1], out var id)) continue;
                if (parts[0] is "switch" or "cover" or "light" or "rgb" or "rgbw" or "input" or "temperature" or "humidity" or "pm1" or "smoke")
                    channels.Add(MakeChannel(parts[0], id, null, pair.Value, parts[0] switch { "input" => "state", "smoke" => "alarm", _ => "output" },
                        parts[0] == "cover" ? "current_pos" : "brightness", null));
            }
            if (componentAttributes is not null)
                foreach (var key in componentAttributes.Keys)
                    if (key.StartsWith("input:", StringComparison.Ordinal) && !components.ContainsKey(key) && int.TryParse(key.AsSpan(6), out var id))
                        channels.Add(MakeChannel("input", id, null, null, "state", "brightness", null));
        }
        return channels;
    }

    private static Channel MakeChannel(string kind, int id, string? endpoint, JsonNode? state, string output, string level, double? meter)
    {
        var title = kind switch
        {
            "switch" => Lang.T("Relej"), "cover" => Lang.T("Roletna"), "input" => Lang.T("Ulaz"), "temperature" => Lang.T("Temperatura"),
            "humidity" => Lang.T("Vlažnost"), "pm1" => Lang.T("Merenje potrošnje"), "smoke" => Lang.T("Detektor dima"), _ => Lang.T("Rasveta")
        };
        var details = new List<string>();
        var on = state.Bool(output);
        if (on is bool active)
            details.Add(Lang.T(kind switch
            {
                "smoke" => active ? "Alarm za dim" : "Nema alarma",
                "input" => active ? "Aktivan" : "Neaktivan",
                _ => active ? "Uključeno" : "Isključeno"
            }));
        var position = kind == "cover" ? state.Str("state") switch
        {
            "open" => Lang.T("Otvorena"), "closed" or "close" => Lang.T("Zatvorena"), "opening" => Lang.T("Otvaranje"),
            "closing" => Lang.T("Zatvaranje"), "stopped" or "stop" => Lang.T("Zaustavljena"), _ => null
        } : null;
        if (position is not null) details.Add(position);
        var pct = kind is "cover" or "light" or "rgb" or "rgbw" ? state.Percent(level) : null;
        if (pct.HasValue) details.Add($"{pct}%");
        if ((state.Number("apower") ?? state.Number("power") ?? meter) is double power) details.Add($"{power:0.##} W");
        if (state.Number("voltage") is double voltage) details.Add($"{voltage:0.#} V");
        if (state.Number("tC") is double temperature) details.Add($"{temperature:0.#} °C");
        if (state.Number("rh") is double humidity) details.Add($"{humidity:0.#}% RH");
        return new(kind, id, $"{title} {id + 1}", endpoint, on, pct, pct.HasValue ? level : null,
            details.Count == 0 ? "—" : string.Join("  ·  ", details));
    }
}
