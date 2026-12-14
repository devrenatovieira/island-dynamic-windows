// SPDX-License-Identifier: GPL-3.0-or-later
// Privacy indicator: a coloured dot for each thing in use — microphone
// (orange), camera (green) — and the name of the app holding it. While either
// is in use the time since the call started ticks next to the name.
//
// Windows records every use in the CapabilityAccessManager consent store
// (HKCU\...\ConsentStore\{microphone,webcam}\<app> and ...\NonPackaged\<app>):
// LastUsedTimeStop is 0 while the app holds the device. A background thread
// waits on RegNotifyChangeKeyValue for both keys, so nothing polls and the UI
// thread only hears about real changes.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Shapes;
using System.Windows.Threading;
using Island.App.Tabs;
using Island.Core;
using Microsoft.Win32;

namespace Island.App.Services;

public sealed class PrivacyService : IIslandService
{
    const string ActivityId = "privacy";
    const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    // Windows writes Start and Stop in bursts: read once things settle
    static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly List<WeakReference<TextBlock>> _clocks = new();
    IIslandHost? _host;
    Thread? _thread;
    ManualResetEvent? _stop;
    CallClock _call;
    string _shownKey = "";
    bool _disposed;

    /// <summary>Raised on the UI thread when <see cref="State"/> changes.</summary>
    public event Action? Changed;

    /// <summary>Who holds the microphone and the camera now (UI thread).</summary>
    public PrivacyState State { get; private set; } = PrivacyState.None;

    public void Start(IIslandHost host)
    {
        _host = host;
        _tick.Tick += (_, _) => UpdateClocks();
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(Apply);
        HomeTab.Sections.Add(HomeSection);
        Apply();
    }

    void Apply()
    {
        if (_disposed || _host is not { } host)
            return;
        if (host.Settings.EnablePrivacy && _thread is null)
        {
            _stop = new ManualResetEvent(false);
            _thread = new Thread(Watch) { IsBackground = true, Name = "privacy-watch" };
            _thread.Start(_stop);
        }
        else if (!host.Settings.EnablePrivacy && _thread is not null)
        {
            StopWatching();
            State = PrivacyState.None;
            Changed?.Invoke();
        }
        Publish();
    }

    void StopWatching()
    {
        _stop?.Set();
        _thread?.Join(TimeSpan.FromSeconds(1));
        _stop?.Dispose();
        _stop = null;
        _thread = null;
    }

    // ------------------------------------------------------------- watcher ---

    void Watch(object? arg)
    {
        var stop = (ManualResetEvent)arg!;
        RegistryKey? mic = null, cam = null;
        try
        {
            mic = Open("microphone");
            cam = Open("webcam");
            if (mic is null && cam is null)
            {
                Log.Info("privacy: no consent store (older Windows?)");
                return;
            }
            using var micChanged = new AutoResetEvent(false);
            using var camChanged = new AutoResetEvent(false);
            var handles = new List<WaitHandle> { stop };
            if (mic is not null)
                handles.Add(micChanged);
            if (cam is not null)
                handles.Add(camChanged);
            while (true)
            {
                // arm before reading so a change in between is not lost
                if (mic is not null && !Arm(mic, micChanged))
                    return;
                if (cam is not null && !Arm(cam, camChanged))
                    return;
                var state = new PrivacyState(Read(mic), Read(cam));
                _host?.Dispatcher.BeginInvoke(() => Received(state));
                if (WaitHandle.WaitAny([.. handles]) == 0 || stop.WaitOne(Settle))
                    return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ObjectDisposedException)
        {
            Log.Error("privacy watch", e);
        }
        finally
        {
            mic?.Dispose();
            cam?.Dispose();
        }
    }

    static RegistryKey? Open(string capability)
    {
        try
        {
            return Registry.CurrentUser.OpenSubKey(ConsentStore + capability);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("privacy open " + capability, e);
            return null;
        }
    }

    static bool Arm(RegistryKey key, AutoResetEvent changed)
    {
        var rc = Native.RegNotifyChangeKeyValue(key.Handle, true,
            Native.REG_NOTIFY_CHANGE_NAME | Native.REG_NOTIFY_CHANGE_LAST_SET, changed.SafeWaitHandle, true);
        if (rc != 0)
            Log.Info($"privacy: RegNotifyChangeKeyValue failed ({rc})");
        return rc == 0;
    }

    /// <summary>Apps holding the device: Store apps directly under the key, programs under NonPackaged.</summary>
    static IReadOnlyList<string> Read(RegistryKey? key)
    {
        if (key is null)
            return [];
        var names = new List<string>();
        try
        {
            foreach (var sub in key.GetSubKeyNames())
            {
                if (sub.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    using var np = key.OpenSubKey(sub);
                    foreach (var program in np?.GetSubKeyNames() ?? [])
                        Check(np!, program, names);
                }
                else
                {
                    Check(key, sub, names);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("privacy read", e);
        }
        return CapabilityApps.Distinct(names);
    }

    static void Check(RegistryKey parent, string name, List<string> names)
    {
        try
        {
            using var k = parent.OpenSubKey(name);
            if (k is not null && CapabilityApps.InUse(k.GetValue("LastUsedTimeStart"), k.GetValue("LastUsedTimeStop")))
                names.Add(CapabilityApps.DisplayName(name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // an app's key went away while we looked: skip it
        }
    }

    // ------------------------------------------------------------ the pill ---

    void Received(PrivacyState state)
    {
        if (_disposed || _host is not { Settings.EnablePrivacy: true })
            return;
        if (state.SameAs(State))
            return;
        State = state;
        Publish();
        Changed?.Invoke();
    }

    void Publish()
    {
        if (_host is not { } host)
            return;
        var st = host.Settings.EnablePrivacy ? State : PrivacyState.None;
        _call = _call.Next(st.Any, DateTimeOffset.Now);
        var timed = st.Any && host.Settings.PrivacyCallTimer;
        if (timed)
            _tick.Start();
        else
            _tick.Stop();
        var kinds = st.Kinds;
        var text = st.Text;
        var key = $"{string.Join(",", kinds)}|{text}|{timed}";
        if (key == _shownKey)
            return;
        _shownKey = key;
        _clocks.Clear();
        if (kinds.Count == 0)
        {
            host.RemoveActivity(ActivityId);
            return;
        }
        host.SetActivity(new LiveActivity
        {
            Id = ActivityId,
            Priority = st.Both ? Priorities.Call : Priorities.Recording,
            Accent = Color(kinds[0]),
            Left = () => Dots(kinds),
            Right = () => timed ? NameAndClock(text) : Ui.Text(text, 12.5, FontWeights.SemiBold, trim: false),
            Bubble = () => Dots(kinds),
            Tab = "controls",
        });
    }

    static string Color(PrivacyKind k) => k == PrivacyKind.Microphone ? PrivacyState.MicColor : PrivacyState.CameraColor;

    static FrameworkElement Dots(IReadOnlyList<PrivacyKind> kinds)
    {
        var row = Ui.Row(4);
        foreach (var k in kinds)
            row.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Ui.Brush(Color(k)), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    FrameworkElement NameAndClock(string text)
    {
        var clock = Ui.Text(CallTime(), 12.5, FontWeights.SemiBold, Ui.FgDim, trim: false);
        Typography.SetNumeralAlignment(clock, FontNumeralAlignment.Tabular);
        _clocks.RemoveAll(w => !w.TryGetTarget(out _));
        _clocks.Add(new WeakReference<TextBlock>(clock));
        return Ui.Row(6, Ui.Text(text, 12.5, FontWeights.SemiBold, trim: false), clock);
    }

    string CallTime() => _call.Elapsed(DateTimeOffset.Now) is { } t ? Timeline.Clock(t) : "";

    void UpdateClocks()
    {
        var t = CallTime();
        foreach (var w in _clocks)
        {
            if (w.TryGetTarget(out var clock))
                clock.Text = t;
        }
    }

    FrameworkElement? HomeSection(IIslandHost host)
    {
        var st = host.Settings.EnablePrivacy ? State : PrivacyState.None;
        if (!st.Any)
            return null;
        var col = Ui.Column(4);
        if (st.Microphone.Count > 0)
            col.Children.Add(Line(PrivacyKind.Microphone, L.F("Microfone em uso: {apps}", ("apps", string.Join(", ", st.Microphone)))));
        if (st.Camera.Count > 0)
            col.Children.Add(Line(PrivacyKind.Camera, L.F("Câmera em uso: {apps}", ("apps", string.Join(", ", st.Camera)))));
        return col;

        static FrameworkElement Line(PrivacyKind k, string text) => Ui.Row(8, Dots([k]), Ui.Text(text, 12.5));
    }

    public void Dispose()
    {
        _disposed = true;
        HomeTab.Sections.Remove(HomeSection);
        _tick.Stop();
        StopWatching();
    }
}
