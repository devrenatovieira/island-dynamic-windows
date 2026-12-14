// SPDX-License-Identifier: GPL-3.0-or-later
// Speakers and microphone: default devices, volume, mute and the device lists,
// kept live through Core Audio notifications. Callbacks arrive on COM worker
// threads: they only ask the UI thread to read the state again.

using System.Runtime.InteropServices;
using Island.App.Interop;

namespace Island.App.Services;

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

public sealed class AudioService : IIslandService, IAudioEndpointVolumeCallback, IMMNotificationClient
{
    static readonly Guid IidEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    const uint ClsctxAll = 0x17;

    IIslandHost? _host;
    IMMDeviceEnumerator? _enumerator;
    IAudioEndpointVolume? _outVolume;
    IAudioEndpointVolume? _inVolume;
    Guid _context = Guid.NewGuid(); // marks our own changes in notifications
    bool _refreshQueued;
    bool _disposed;

    /// <summary>Raised on the UI thread after any change.</summary>
    public event Action? Changed;

    public bool Available => _enumerator is not null;
    public string? OutputName { get; private set; }
    public double Volume { get; private set; }
    public bool Muted { get; private set; }
    public string? InputName { get; private set; }
    public bool MicMuted { get; private set; }
    public IReadOnlyList<AudioDevice> Outputs { get; private set; } = [];
    public IReadOnlyList<AudioDevice> Inputs { get; private set; } = [];

    public void Start(IIslandHost host)
    {
        _host = host;
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            _enumerator.RegisterEndpointNotificationCallback(this);
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Log.Error("core audio unavailable", e);
            _enumerator = null;
        }
        Refresh();
    }

    void QueueRefresh()
    {
        if (_disposed || _refreshQueued || _host is null)
            return;
        _refreshQueued = true;
        _host.Dispatcher.BeginInvoke(() =>
        {
            _refreshQueued = false;
            Refresh();
        });
    }

    void Refresh()
    {
        if (_disposed)
            return;
        try
        {
            Rebind(EDataFlow.Render, ref _outVolume, out var outName, out var outId);
            Rebind(EDataFlow.Capture, ref _inVolume, out var inName, out var inId);
            OutputName = outName;
            InputName = inName;
            if (_outVolume is not null)
            {
                _outVolume.GetMasterVolumeLevelScalar(out var level);
                _outVolume.GetMute(out var muted);
                Volume = level;
                Muted = muted;
            }
            if (_inVolume is not null)
            {
                _inVolume.GetMute(out var micMuted);
                MicMuted = micMuted;
            }
            Outputs = List(EDataFlow.Render, outId);
            Inputs = List(EDataFlow.Capture, inId);
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            // a device vanished while we read it: the notification that follows brings it right
            Log.Error("audio refresh", e);
        }
        Changed?.Invoke();
    }

    /// <summary>Follow the default device of a direction; re-register the volume callback when it changes.</summary>
    void Rebind(EDataFlow flow, ref IAudioEndpointVolume? volume, out string? name, out string? id)
    {
        name = null;
        id = null;
        if (_enumerator is null || _enumerator.GetDefaultAudioEndpoint(flow, ERole.Multimedia, out var device) != 0 || device is null)
        {
            Drop(ref volume);
            return;
        }
        device.GetId(out var devId);
        id = devId;
        name = FriendlyName(device);
        var iid = IidEndpointVolume;
        if (device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var obj) != 0 || obj is not IAudioEndpointVolume v)
        {
            Drop(ref volume);
            return;
        }
        Drop(ref volume);
        volume = v;
        volume.RegisterControlChangeNotify(this);
    }

    void Drop(ref IAudioEndpointVolume? volume)
    {
        if (volume is null)
            return;
        try
        {
            volume.UnregisterControlChangeNotify(this);
        }
        catch (COMException)
        {
        }
        volume = null;
    }

    IReadOnlyList<AudioDevice> List(EDataFlow flow, string? defaultId)
    {
        var list = new List<AudioDevice>();
        if (_enumerator is null || _enumerator.EnumAudioEndpoints(flow, DeviceState.Active, out var coll) != 0 || coll is null)
            return list;
        coll.GetCount(out var n);
        for (uint i = 0; i < n; i++)
        {
            if (coll.Item(i, out var d) != 0 || d is null)
                continue;
            d.GetId(out var id);
            list.Add(new AudioDevice(id, FriendlyName(d) ?? id, id == defaultId));
        }
        return list;
    }

    static string? FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(0 /* STGM_READ */, out var store) != 0 || store is null)
            return null;
        var key = PropertyKey.FriendlyName;
        if (store.GetValue(ref key, out var pv) != 0)
            return null;
        try
        {
            return pv.AsString();
        }
        finally
        {
            Ole32.PropVariantClear(ref pv);
        }
    }

    // ------------------------------------------------------------ commands ---

    public void SetVolume(double level) => Try("set volume", () =>
    {
        var v = (float)Math.Clamp(level, 0, 1);
        _outVolume?.SetMasterVolumeLevelScalar(v, ref _context);
        if (v > 0 && Muted)
            _outVolume?.SetMute(false, ref _context);
        Volume = v;
    });

    public void ToggleMute() => Try("mute", () => _outVolume?.SetMute(!Muted, ref _context));

    public void ToggleMicMute() => Try("mic mute", () => _inVolume?.SetMute(!MicMuted, ref _context));

    public void SetDefault(string id) => Try("default device", () =>
    {
        var policy = (IPolicyConfig)new PolicyConfigClientCom();
        foreach (var role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
            policy.SetDefaultEndpoint(id, role);
    });

    void Try(string what, Action a)
    {
        try
        {
            a();
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            Log.Error(what, e);
        }
        QueueRefresh();
    }

    // ------------------------------------------------- COM notifications ---

    int IAudioEndpointVolumeCallback.OnNotify(IntPtr data)
    {
        QueueRefresh();
        return 0;
    }

    int IMMNotificationClient.OnDeviceStateChanged(string id, uint state) { QueueRefresh(); return 0; }
    int IMMNotificationClient.OnDeviceAdded(string id) { QueueRefresh(); return 0; }
    int IMMNotificationClient.OnDeviceRemoved(string id) { QueueRefresh(); return 0; }
    int IMMNotificationClient.OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? id) { QueueRefresh(); return 0; }
    int IMMNotificationClient.OnPropertyValueChanged(string id, PropertyKey key) => 0; // fires constantly; names rarely change

    public void Dispose()
    {
        _disposed = true;
        try
        {
            Drop(ref _outVolume);
            Drop(ref _inVolume);
            _enumerator?.UnregisterEndpointNotificationCallback(this);
        }
        catch (COMException e)
        {
            Log.Error("audio dispose", e);
        }
    }
}
