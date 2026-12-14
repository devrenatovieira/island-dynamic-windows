// SPDX-License-Identifier: GPL-3.0-or-later
// Wi-Fi and Bluetooth through WinRT: radio on/off, the network list with
// connecting (password typed in the island), paired Bluetooth devices with
// their connection state, and pairing nearby ones.
//
// Windows may refuse access (privacy settings, no adapter, location off for
// the Wi-Fi scan): every call is guarded and the tab shows why.

using System.Collections.Concurrent;
using Island.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace Island.App.Services;

public sealed record WifiNetwork(string Ssid, int Bars, bool Secure, bool Connected, bool Saved);

public sealed record BtDevice(string Id, string Name, bool Paired, bool Connected);

public enum WifiConnectResult { Connected, NeedsPassword, WrongPassword, Failed }

public sealed class WirelessService : IIslandService
{
    IIslandHost? _host;
    Radio? _wifiRadio;
    Radio? _btRadio;
    WiFiAdapter? _wifi;
    DeviceWatcher? _pairedWatcher;
    DeviceWatcher? _nearbyWatcher;
    readonly ConcurrentDictionary<string, BluetoothDevice> _paired = new();
    readonly ConcurrentDictionary<string, DeviceInformation> _nearby = new();
    bool _changeQueued;
    bool _disposed;

    /// <summary>Raised on the UI thread after any change.</summary>
    public event Action? Changed;

    public bool HasWifi => _wifi is not null || _wifiRadio is not null;
    public bool WifiOn => _wifiRadio?.State == RadioState.On;
    public bool WifiAccessDenied { get; private set; }
    public string? ConnectedSsid { get; private set; }
    public int ConnectedBars { get; private set; }
    public IReadOnlyList<WifiNetwork> Networks { get; private set; } = [];
    public bool Scanning { get; private set; }

    public bool HasBluetooth => _btRadio is not null;
    public bool BluetoothOn => _btRadio?.State == RadioState.On;
    public bool Discovering => _nearbyWatcher is not null;
    public IReadOnlyList<BtDevice> PairedDevices { get; private set; } = [];
    public IReadOnlyList<BtDevice> NearbyDevices { get; private set; } = [];

    public void Start(IIslandHost host)
    {
        _host = host;
        _ = InitAsync();
    }

    async Task InitAsync()
    {
        try
        {
            if (await Radio.RequestAccessAsync() == RadioAccessStatus.Allowed)
            {
                foreach (var r in await Radio.GetRadiosAsync())
                {
                    if (r.Kind == RadioKind.WiFi && _wifiRadio is null)
                        _wifiRadio = r;
                    else if (r.Kind == RadioKind.Bluetooth && _btRadio is null)
                        _btRadio = r;
                    else
                        continue;
                    r.StateChanged += (_, _) => QueueChanged(refreshWifi: true);
                }
            }
        }
        catch (Exception e)
        {
            Log.Error("radios", e);
        }

        try
        {
            if (await WiFiAdapter.RequestAccessAsync() == WiFiAccessStatus.Allowed)
            {
                var adapters = await WiFiAdapter.FindAllAdaptersAsync();
                _wifi = adapters.FirstOrDefault();
                if (_wifi is not null)
                    _wifi.AvailableNetworksChanged += (_, _) => QueueChanged(refreshWifi: true);
            }
            else
            {
                WifiAccessDenied = true;
            }
        }
        catch (Exception e)
        {
            Log.Error("wifi adapter", e);
        }
        NetworkInformation.NetworkStatusChanged += OnNetworkStatus;

        StartPairedWatcher();
        await RefreshWifiAsync();
    }

    void OnNetworkStatus(object? sender) => QueueChanged(refreshWifi: true);

    void QueueChanged(bool refreshWifi = false)
    {
        if (_disposed || _host is null)
            return;
        if (refreshWifi)
        {
            _ = RefreshWifiAsync();
            return;
        }
        if (_changeQueued)
            return;
        _changeQueued = true;
        _host.Dispatcher.BeginInvoke(() =>
        {
            _changeQueued = false;
            PairedDevices = _paired.Values
                .Select(d => new BtDevice(d.DeviceId, d.Name, true, d.ConnectionStatus == BluetoothConnectionStatus.Connected))
                .OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            NearbyDevices = _nearby.Values
                .Where(d => !string.IsNullOrWhiteSpace(d.Name))
                .Select(d => new BtDevice(d.Id, d.Name, false, false))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Changed?.Invoke();
        });
    }

    // ---------------------------------------------------------------- Wi-Fi ---

    async Task RefreshWifiAsync()
    {
        string? ssid = null;
        var bars = 0;
        var networks = new List<WifiNetwork>();
        try
        {
            if (_wifi is not null)
            {
                var profile = await _wifi.NetworkAdapter.GetConnectedProfileAsync();
                if (profile is { IsWlanConnectionProfile: true })
                {
                    ssid = profile.WlanConnectionProfileDetails.GetConnectedSsid();
                    bars = profile.GetSignalBars() ?? 0;
                }
                var saved = SavedProfiles();
                // one row per name, the strongest access point
                networks = _wifi.NetworkReport.AvailableNetworks
                    .Where(n => !string.IsNullOrEmpty(n.Ssid))
                    .GroupBy(n => n.Ssid)
                    .Select(g => g.OrderByDescending(n => n.SignalBars).First())
                    .Select(n => new WifiNetwork(n.Ssid, n.SignalBars, IsSecure(n), n.Ssid == ssid, saved.Contains(n.Ssid)))
                    .OrderByDescending(n => n.Connected).ThenByDescending(n => n.Bars).ThenBy(n => n.Ssid)
                    .ToList();
            }
        }
        catch (Exception e)
        {
            Log.Error("wifi refresh", e);
        }
        _host?.Dispatcher.BeginInvoke(() =>
        {
            ConnectedSsid = ssid;
            ConnectedBars = bars;
            Networks = networks;
            QueueChanged();
        });
    }

    static bool IsSecure(WiFiAvailableNetwork n) =>
        n.SecuritySettings.NetworkAuthenticationType is not (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None);

    static HashSet<string> SavedProfiles()
    {
        var set = new HashSet<string>();
        try
        {
            foreach (var p in NetworkInformation.GetConnectionProfiles())
            {
                if (p.IsWlanConnectionProfile)
                    set.Add(p.ProfileName);
            }
        }
        catch (Exception e)
        {
            Log.Error("wifi profiles", e);
        }
        return set;
    }

    /// <summary>Look for networks again (the list asks while it is open).</summary>
    public void Scan()
    {
        if (_wifi is null || Scanning)
            return;
        Scanning = true;
        QueueChanged();
        _ = Run();

        async Task Run()
        {
            try
            {
                await _wifi.ScanAsync();
            }
            catch (Exception e)
            {
                Log.Error("wifi scan", e);
            }
            Scanning = false;
            await RefreshWifiAsync();
        }
    }

    public async Task<WifiConnectResult> ConnectAsync(string ssid, string? password)
    {
        if (_wifi is null)
            return WifiConnectResult.Failed;
        try
        {
            var network = _wifi.NetworkReport.AvailableNetworks.Where(n => n.Ssid == ssid).OrderByDescending(n => n.SignalBars).FirstOrDefault();
            if (network is null)
                return WifiConnectResult.Failed;
            WiFiConnectionResult result;
            if (password is null)
            {
                // open or already saved: Windows uses the stored key
                result = await _wifi.ConnectAsync(network, WiFiReconnectionKind.Automatic);
            }
            else
            {
                result = await _wifi.ConnectAsync(network, WiFiReconnectionKind.Automatic, new PasswordCredential { Password = password });
            }
            await RefreshWifiAsync();
            return result.ConnectionStatus switch
            {
                WiFiConnectionStatus.Success => WifiConnectResult.Connected,
                WiFiConnectionStatus.InvalidCredential => password is null ? WifiConnectResult.NeedsPassword : WifiConnectResult.WrongPassword,
                _ => WifiConnectResult.Failed,
            };
        }
        catch (Exception e)
        {
            Log.Error("wifi connect", e);
            return WifiConnectResult.Failed;
        }
    }

    public void Disconnect()
    {
        try
        {
            _wifi?.Disconnect();
        }
        catch (Exception e)
        {
            Log.Error("wifi disconnect", e);
        }
        _ = RefreshWifiAsync();
    }

    public void SetWifi(bool on) => SetRadio(_wifiRadio, on);

    public void SetBluetooth(bool on) => SetRadio(_btRadio, on);

    void SetRadio(Radio? radio, bool on)
    {
        if (radio is null)
            return;
        _ = Run();

        async Task Run()
        {
            try
            {
                await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
            }
            catch (Exception e)
            {
                Log.Error("radio state", e);
            }
            QueueChanged(refreshWifi: true);
        }
    }

    // ------------------------------------------------------------ Bluetooth ---

    void StartPairedWatcher()
    {
        try
        {
            _pairedWatcher = DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
            _pairedWatcher.Added += (sender, info) => _ = AddPairedAsync(info.Id);
            _pairedWatcher.Removed += (sender, upd) =>
            {
                if (_paired.TryRemove(upd.Id, out var d))
                    d.Dispose();
                QueueChanged();
            };
            _pairedWatcher.Start();
        }
        catch (Exception e)
        {
            Log.Error("bluetooth watcher", e);
        }
    }

    async Task AddPairedAsync(string id)
    {
        try
        {
            var device = await BluetoothDevice.FromIdAsync(id);
            if (device is null || _disposed)
                return;
            device.ConnectionStatusChanged += (_, _) => QueueChanged();
            device.NameChanged += (_, _) => QueueChanged();
            _paired[id] = device;
            _nearby.TryRemove(id, out _);
            QueueChanged();
        }
        catch (Exception e)
        {
            Log.Error("bluetooth device", e);
        }
    }

    /// <summary>Look for nearby devices while the list is open; stop when it closes.</summary>
    public void Discover(bool on)
    {
        try
        {
            if (on && _nearbyWatcher is null && BluetoothOn)
            {
                _nearby.Clear();
                var w = DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(false));
                w.Added += (sender, info) => { _nearby[info.Id] = info; QueueChanged(); };
                w.Updated += (sender, upd) =>
                {
                    if (_nearby.TryGetValue(upd.Id, out var info))
                        info.Update(upd);
                    QueueChanged();
                };
                w.Removed += (sender, upd) => { _nearby.TryRemove(upd.Id, out _); QueueChanged(); };
                _nearbyWatcher = w;
                w.Start();
            }
            else if (!on && _nearbyWatcher is { } watcher)
            {
                _nearbyWatcher = null;
                if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
                    watcher.Stop();
                _nearby.Clear();
            }
        }
        catch (Exception e)
        {
            Log.Error("bluetooth discover", e);
            _nearbyWatcher = null;
        }
        QueueChanged();
    }

    /// <summary>Pair a nearby device. A PIN to compare or type on the device comes as a toast.</summary>
    public async Task<bool> PairAsync(string id)
    {
        if (!_nearby.TryGetValue(id, out var info))
            return false;
        try
        {
            var custom = info.Pairing.Custom;
            void OnRequest(DeviceInformationCustomPairing s, DevicePairingRequestedEventArgs e)
            {
                if (e.PairingKind is DevicePairingKinds.DisplayPin or DevicePairingKinds.ConfirmPinMatch && !string.IsNullOrEmpty(e.Pin))
                {
                    _host?.Toast(new Toast
                    {
                        Id = "bt-pin",
                        Glyph = "",
                        Title = L.F("PIN de pareamento: {pin}", ("pin", e.Pin)),
                        Subtitle = info.Name,
                        Duration = TimeSpan.FromSeconds(20),
                    });
                }
                e.Accept();
            }
            custom.PairingRequested += OnRequest;
            try
            {
                var kinds = DevicePairingKinds.ConfirmOnly | DevicePairingKinds.DisplayPin | DevicePairingKinds.ConfirmPinMatch;
                var result = await custom.PairAsync(kinds);
                var ok = result.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired;
                if (ok)
                    await AddPairedAsync(id);
                return ok;
            }
            finally
            {
                custom.PairingRequested -= OnRequest;
            }
        }
        catch (Exception e)
        {
            Log.Error("bluetooth pair", e);
            return false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            NetworkInformation.NetworkStatusChanged -= OnNetworkStatus;
            Discover(false);
            if (_pairedWatcher is { Status: DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted })
                _pairedWatcher.Stop();
            foreach (var d in _paired.Values)
                d.Dispose();
            _paired.Clear();
        }
        catch (Exception e)
        {
            Log.Error("wireless dispose", e);
        }
    }
}
