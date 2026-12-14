// SPDX-License-Identifier: GPL-3.0-or-later
// Timers: the main countdown (the big ring in the Timers tab), any number of
// extra countdowns kept running beside it, and a stopwatch. The pill shows the
// countdown that ends first; the stopwatch has its own activity. A focus block
// can turn the island's Do not disturb on while it runs.
//
// Nothing ticks when nothing runs. While something runs, one timer fires when
// the shown seconds change, so the pill is touched at most once per second.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Island.App.Tabs;
using Island.Core;

namespace Island.App.Services;

public sealed class TimerService : IIslandService
{
    public const string Orange = "#ff9f0a";
    const string Cyan = "#64d2ff";
    const string TimerId = "timer";
    const string StopwatchId = "stopwatch";
    public const string TabId = "timers";

    static readonly long Origin = System.Diagnostics.Stopwatch.GetTimestamp();

    readonly DispatcherTimer _tick = new(DispatcherPriority.Normal);
    readonly List<WeakReference<TextBlock>> _labels = new();
    readonly List<WeakReference<ProgressRing>> _rings = new();
    readonly List<WeakReference<TextBlock>> _swLabels = new();
    IIslandHost? _host;
    IslandTimer? _shown;
    string _shownKey = "";
    string _swKey = "";
    bool _enabled;
    /// <summary>Null while focus does not hold Do not disturb; else whether it was on before.</summary>
    bool? _focusWasOn;

    public TimerService() => Board = new TimerBoard(Now, 25);

    /// <summary>A monotonic clock: a change of the wall clock does not stretch a timer.</summary>
    static TimeSpan Now() => System.Diagnostics.Stopwatch.GetElapsedTime(Origin);

    public TimerBoard Board { get; private set; }

    /// <summary>Timers were added, removed, started or paused (UI thread).</summary>
    public event Action? Changed;
    /// <summary>The shown seconds changed (UI thread, at most once per second per timer).</summary>
    public event Action? Ticked;

    public void Start(IIslandHost host)
    {
        _host = host;
        Board = new TimerBoard(Now, host.Settings.TimerLastMinutes);
        _enabled = host.Settings.EnableTimers;
        _tick.Tick += (_, _) => Tick();
        // the app died while focus held Do not disturb: give the banners back
        if (host.Settings.FocusDndHeld)
            host.Store.Update(s => { s.DoNotDisturb = false; s.FocusDndHeld = false; });
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(OnSettings);
        HomeTab.Sections.Add(HomeSection);
    }

    void OnSettings()
    {
        if (_host is null)
            return;
        var enabled = _host.Settings.EnableTimers;
        var force = enabled != _enabled;
        _enabled = enabled;
        if (force)
            SyncActivity(force: true);
        SyncFocus();
    }

    // ------------------------------------------------------------ commands ---

    /// <summary>A new main countdown, started.</summary>
    public void StartMain(int minutes, string? label = null, bool focus = false)
    {
        minutes = Math.Max(1, minutes);
        Board.Start(TimeSpan.FromMinutes(minutes), label, focus);
        if (_host is { } h && h.Settings.TimerLastMinutes != minutes)
            h.Store.Update(s => s.TimerLastMinutes = minutes);
        OnChanged();
    }

    public void ToggleMain()
    {
        Board.Main.Toggle(Board.Now);
        OnChanged();
    }

    public void AddMinutes(int m)
    {
        Board.Main.Add(TimeSpan.FromMinutes(m), Board.Now);
        OnChanged();
    }

    public void ResetMain()
    {
        Board.Main.Reset();
        OnChanged();
    }

    public void KeepAndNew()
    {
        if (Board.KeepAndNew())
            OnChanged();
    }

    public void Toggle(IslandTimer t)
    {
        t.Toggle(Board.Now);
        OnChanged();
    }

    public void Remove(IslandTimer t)
    {
        Board.Remove(t);
        OnChanged();
    }

    public void ToggleStopwatch() => Toggle(Board.Stopwatch);

    public void ResetStopwatch()
    {
        Board.Stopwatch.Reset();
        OnChanged();
    }

    // ------------------------------------------------------------- ticking ---

    void OnChanged()
    {
        Arm();
        SyncActivity();
        SyncFocus();
        Changed?.Invoke();
    }

    /// <summary>Fire when the next shown second changes; stop when nothing runs.</summary>
    void Arm()
    {
        _tick.Stop();
        if (Board.NextChange() is not { } wait)
            return;
        // a hair late, so the value has really crossed the second when we read it
        _tick.Interval = wait + TimeSpan.FromMilliseconds(15);
        _tick.Start();
    }

    void Tick()
    {
        var finished = Board.TakeFinished();
        if (finished.Count > 0)
        {
            OnChanged();
            foreach (var t in finished)
                Finish(t);
        }
        else
        {
            Arm();
        }
        UpdateLabels();
        Ticked?.Invoke();
    }

    void Finish(IslandTimer t)
    {
        if (_host is not { } host)
            return;
        if (host.Settings.TimerSound)
        {
            try
            {
                System.Media.SystemSounds.Asterisk.Play();
            }
            catch (InvalidOperationException e)
            {
                Log.Error("timer sound", e);
            }
        }
        var minutes = (int)Math.Round(t.Duration.TotalMinutes);
        host.Toast(new Toast
        {
            Id = "timer-done",
            Glyph = "",
            Title = L.F("{timer} concluído", ("timer", t.Label)),
            Subtitle = L.F("{n} min", ("n", minutes)),
            Accent = Orange,
            Duration = TimeSpan.FromSeconds(8),
            Tab = TabId,
        });
    }

    // -------------------------------------------------------------- island ---

    void SyncActivity(bool force = false)
    {
        if (_host is not { } host)
            return;
        var enabled = host.Settings.EnableTimers;
        var shown = enabled ? Board.Soonest() : null;
        var count = Board.Countdowns.Count(t => t.Active);
        var key = shown is null ? "" : $"{count}:{shown.Running}";
        if (force || shown != _shown || key != _shownKey)
            ShowTimer(host, shown, key);
        ShowStopwatch(host, enabled && Board.Stopwatch.Active, force);
        UpdateLabels();
    }

    void ShowTimer(IIslandHost host, IslandTimer? shown, string key)
    {
        _shown = shown;
        _shownKey = key;
        if (shown is null)
        {
            host.RemoveActivity(TimerId);
            return;
        }
        var orange = Ui.Brush(Orange);
        ProgressRing Ring(double size)
        {
            var r = new ProgressRing(size, 3, orange, shown.Progress(Board.Now));
            _rings.Add(new WeakReference<ProgressRing>(r));
            return r;
        }
        host.SetActivity(new LiveActivity
        {
            Id = TimerId,
            Priority = Priorities.Timer,
            Accent = Orange,
            Tab = TabId,
            Left = () =>
            {
                var r = Ring(20);
                r.Children.Add(Ui.Icon(shown.Running ? "" : "", 8, orange));
                return r;
            },
            Right = () => Track(_labels, Clock(shown, orange)),
            Bubble = () => Ring(20),
        });
    }

    void ShowStopwatch(IIslandHost host, bool on, bool force)
    {
        var key = on ? $"{Board.Stopwatch.Running}" : "";
        if (key == _swKey && !force)
            return;
        _swKey = key;
        if (!on)
        {
            host.RemoveActivity(StopwatchId);
            return;
        }
        var cyan = Ui.Brush(Cyan);
        FrameworkElement Icon() => Ui.Icon(Board.Stopwatch.Running ? "" : "", 14, cyan);
        host.SetActivity(new LiveActivity
        {
            Id = StopwatchId,
            Priority = Priorities.Timer - 1,
            Accent = Cyan,
            Tab = TabId,
            Left = Icon,
            Right = () => Track(_swLabels, Clock(Board.Stopwatch, cyan)),
            Bubble = Icon,
        });
    }

    TextBlock Clock(IslandTimer t, System.Windows.Media.Brush fg)
    {
        var text = Ui.Text(Shown(t), 13, FontWeights.SemiBold, fg, trim: false);
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        return text;
    }

    static TextBlock Track(List<WeakReference<TextBlock>> list, TextBlock t)
    {
        list.RemoveAll(w => !w.TryGetTarget(out _));
        list.Add(new WeakReference<TextBlock>(t));
        return t;
    }

    /// <summary>"4:59" for a countdown (rounded up), "0:12" for the stopwatch.</summary>
    public string Shown(IslandTimer t) => Format.Duration(TimeSpan.FromSeconds(t.ShownSeconds(Board.Now)));

    void UpdateLabels()
    {
        var relayout = false;
        if (_shown is { } shown)
        {
            var text = Shown(shown);
            relayout |= SetAll(_labels, text);
            var p = shown.Progress(Board.Now);
            _rings.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var w in _rings)
            {
                if (w.TryGetTarget(out var r))
                    r.SetProgress(p);
            }
        }
        relayout |= SetAll(_swLabels, Shown(Board.Stopwatch));
        // "9:59" → "10:00" makes the pill wider
        if (relayout)
            _host?.Relayout();
    }

    /// <summary>Set every live label; true when the text changed length.</summary>
    static bool SetAll(List<WeakReference<TextBlock>> list, string text)
    {
        var grew = false;
        list.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var w in list)
        {
            if (!w.TryGetTarget(out var t) || t.Text == text)
                continue;
            grew |= t.Text.Length != text.Length;
            t.Text = text;
        }
        return grew;
    }

    FrameworkElement? HomeSection(IIslandHost host)
    {
        if (!host.Settings.EnableTimers || Board.Soonest() is not { } t)
            return null;
        var row = Ui.Row(8, Ui.Icon("", 13, Ui.Brush(Orange)), Ui.Text($"{t.Label} · {Shown(t)}", 12.5, fg: Ui.FgDim));
        return row;
    }

    // ------------------------------------------------- focus → Do not disturb ---

    void SyncFocus()
    {
        if (_host is not { } host)
            return;
        var s = host.Settings;
        var want = s.EnableTimers && s.FocusModeDnd && Board.FocusRunning;
        var (set, wasOn) = FocusDnd.Decide(want, _focusWasOn, s.DoNotDisturb);
        _focusWasOn = wasOn;
        var held = wasOn == false; // we turned it on: survives a crash
        if (set is not null || held != s.FocusDndHeld)
        {
            host.Store.Update(x =>
            {
                if (set is { } v)
                    x.DoNotDisturb = v;
                x.FocusDndHeld = held;
            });
        }
    }

    public void Dispose()
    {
        _tick.Stop();
        if (_host is { } host)
        {
            if (_focusWasOn is not null)
            {
                foreach (var t in Board.Countdowns)
                    t.Pause(Board.Now);
                SyncFocus();
            }
            host.RemoveActivity(TimerId);
            host.RemoveActivity(StopwatchId);
        }
        HomeTab.Sections.Remove(HomeSection);
    }
}
