// SPDX-License-Identifier: GPL-3.0-or-later
// Timer and stopwatch math, free of WPF so it can be unit tested. Port of the
// Linux lib/timers.js and the state of services/timer.js. Times are offsets on
// a monotonic clock passed in as `now`; the board takes the clock as a function
// so tests can drive it.

namespace Island.Core;

public enum TimerKind { Countdown, Stopwatch }

/// <summary>A countdown or a stopwatch.</summary>
public sealed class IslandTimer
{
    public IslandTimer(TimerKind kind, TimeSpan duration = default, string label = "", bool focus = false)
    {
        Kind = kind;
        Label = label;
        Focus = focus;
        Duration = kind == TimerKind.Countdown && duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
        Base = Duration;
    }

    public TimerKind Kind { get; }
    public string Label { get; }
    /// <summary>A Pomodoro focus block: while it runs, Do not disturb may hold.</summary>
    public bool Focus { get; }
    public TimeSpan Duration { get; private set; }
    /// <summary>Left (countdown) or counted (stopwatch) when last paused.</summary>
    TimeSpan Base { get; set; }
    TimeSpan Since { get; set; }
    public bool Running { get; private set; }
    /// <summary>Started and not reset or finished.</summary>
    public bool Active { get; private set; }

    /// <summary>Left on a countdown, counted on a stopwatch.</summary>
    public TimeSpan Value(TimeSpan now)
    {
        var ran = Running ? Max(TimeSpan.Zero, now - Since) : TimeSpan.Zero;
        return Kind == TimerKind.Countdown ? Max(TimeSpan.Zero, Base - ran) : Base + ran;
    }

    /// <summary>0 → 1 as a countdown runs out; 0 for a stopwatch.</summary>
    public double Progress(TimeSpan now) =>
        Kind != TimerKind.Countdown || Duration <= TimeSpan.Zero ? 0 : Math.Clamp(1 - Value(now) / Duration, 0, 1);

    public void Start(TimeSpan now)
    {
        if (Running)
            return;
        if (Kind == TimerKind.Countdown && Base <= TimeSpan.Zero)
            Base = Duration;
        Since = now;
        Running = true;
        Active = true;
    }

    public void Pause(TimeSpan now)
    {
        if (!Running)
            return;
        Base = Value(now);
        Running = false;
    }

    public void Toggle(TimeSpan now)
    {
        if (Running)
            Pause(now);
        else
            Start(now);
    }

    public void Reset()
    {
        Running = false;
        Active = false;
        Base = Kind == TimerKind.Countdown ? Duration : TimeSpan.Zero;
    }

    /// <summary>± time on a countdown; the total grows when needed, never below 0 left.</summary>
    public void Add(TimeSpan delta, TimeSpan now)
    {
        if (Kind != TimerKind.Countdown)
            return;
        var left = Max(TimeSpan.Zero, Value(now) + delta);
        Duration = Max(Duration + delta, left);
        Base = left;
        Since = now;
    }

    /// <summary>A running countdown that reached zero.</summary>
    public bool IsDone(TimeSpan now) => Kind == TimerKind.Countdown && Running && Value(now) <= TimeSpan.Zero;

    /// <summary>Whole seconds as shown: rounded up on a countdown, down on a stopwatch.</summary>
    public long ShownSeconds(TimeSpan now)
    {
        var s = Value(now).TotalSeconds;
        return Kind == TimerKind.Countdown ? (long)Math.Ceiling(s - 1e-9) : (long)Math.Floor(s + 1e-9);
    }

    /// <summary>Time until the shown seconds change; null when not running.</summary>
    public TimeSpan? NextChange(TimeSpan now)
    {
        if (!Running)
            return null;
        var v = Value(now).TotalSeconds;
        var frac = v - Math.Floor(v);
        // a countdown changes when it crosses a whole second going down, a stopwatch going up
        var wait = Kind == TimerKind.Countdown ? frac : 1 - frac;
        if (wait <= 1e-6)
            wait = 1;
        return TimeSpan.FromSeconds(wait);
    }

    static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}

/// <summary>
/// The main countdown (the ring in the Timers tab), any number of extra
/// countdowns kept running beside it, and one stopwatch.
/// </summary>
public sealed class TimerBoard
{
    readonly Func<TimeSpan> _clock;

    public TimerBoard(Func<TimeSpan> clock, int lastMinutes)
    {
        _clock = clock;
        Main = new IslandTimer(TimerKind.Countdown, TimeSpan.FromMinutes(Math.Max(1, lastMinutes)), DefaultLabel);
    }

    /// <summary>Label of a plain timer.</summary>
    public static string DefaultLabel => L.T("Timer");
    public static string FocusLabel => L.T("Foco");
    public static string BreakLabel => L.T("Pausa");

    public TimeSpan Now => _clock();
    public IslandTimer Main { get; private set; }
    public List<IslandTimer> Extras { get; } = new();
    public IslandTimer Stopwatch { get; } = new(TimerKind.Stopwatch);

    public IEnumerable<IslandTimer> Countdowns => Extras.Prepend(Main);
    public IEnumerable<IslandTimer> All => Countdowns.Append(Stopwatch);
    public bool AnyRunning => All.Any(t => t.Running);

    /// <summary>A fresh main countdown (the previous one is dropped).</summary>
    public void Set(TimeSpan duration, string? label = null, bool focus = false)
    {
        Main.Reset();
        Main = new IslandTimer(TimerKind.Countdown, duration, label ?? DefaultLabel, focus);
    }

    public void Start(TimeSpan duration, string? label = null, bool focus = false)
    {
        Set(duration, label, focus);
        Main.Start(Now);
    }

    /// <summary>Keep the main countdown running in the list and free the ring for another.</summary>
    public bool KeepAndNew()
    {
        if (!Main.Active)
            return false;
        Extras.Add(Main);
        Main = new IslandTimer(TimerKind.Countdown, Main.Duration, DefaultLabel);
        return true;
    }

    public void Remove(IslandTimer t) => Extras.Remove(t);

    /// <summary>Countdowns that reached zero now; each is reset and an extra one leaves the list.</summary>
    public IReadOnlyList<IslandTimer> TakeFinished()
    {
        var now = Now;
        var done = Countdowns.Where(t => t.IsDone(now)).ToList();
        foreach (var t in done)
        {
            t.Reset();
            if (t != Main)
                Extras.Remove(t);
        }
        return done;
    }

    /// <summary>The active countdown that ends first (running ones before paused ones).</summary>
    public IslandTimer? Soonest()
    {
        var now = Now;
        IslandTimer? best = null;
        foreach (var t in Countdowns)
        {
            if (!t.Active)
                continue;
            if (best is null || (t.Running && !best.Running) || (t.Running == best.Running && t.Value(now) < best.Value(now)))
                best = t;
        }
        return best;
    }

    /// <summary>Time until anything on screen changes; null when nothing runs (no ticking at all).</summary>
    public TimeSpan? NextChange()
    {
        var now = Now;
        TimeSpan? best = null;
        foreach (var t in All)
        {
            if (t.NextChange(now) is { } w && (best is null || w < best))
                best = w;
        }
        return best;
    }

    /// <summary>A focus block is running.</summary>
    public bool FocusRunning => Countdowns.Any(t => t.Running && t.Focus);
}

/// <summary>
/// The focus block turns the island's Do not disturb on while it runs, then
/// puts it back as it was. Pure decisions; the caller applies them.
/// </summary>
public static class FocusDnd
{
    /// <param name="want">Focus is running and the option is on.</param>
    /// <param name="wasOn">Null while focus does not hold Do not disturb; otherwise whether it was already on when focus took it.</param>
    /// <param name="dndOn">Do not disturb is on right now.</param>
    /// <returns>The new Do not disturb value (null = leave it) and the new <paramref name="wasOn"/>.</returns>
    public static (bool? SetDnd, bool? WasOn) Decide(bool want, bool? wasOn, bool dndOn)
    {
        if (want && wasOn is null)
            return (dndOn ? null : true, dndOn);
        if (!want && wasOn is { } before)
            // it was already on, or you switched it off by hand meanwhile: leave it alone
            return (!before && dndOn ? false : null, null);
        return (null, wasOn);
    }
}
