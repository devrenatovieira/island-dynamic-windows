// SPDX-License-Identifier: GPL-3.0-or-later

using Island.Core;

namespace Island.Core.Tests;

/// <summary>A clock the test moves by hand.</summary>
sealed class FakeClock
{
    public TimeSpan Now { get; set; } = TimeSpan.FromSeconds(1000);
    public void Advance(double seconds) => Now += TimeSpan.FromSeconds(seconds);
}

public class TimerTests
{
    static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    [Fact]
    public void Countdown_runs_pauses_and_resumes()
    {
        var t = new IslandTimer(TimerKind.Countdown, S(60));
        Assert.Equal(S(60), t.Value(S(0)));
        t.Start(S(0));
        Assert.True(t.Running && t.Active);
        Assert.Equal(S(50), t.Value(S(10)));
        Assert.Equal(1 / 6.0, t.Progress(S(10)), 6);
        t.Pause(S(10));
        Assert.Equal(S(50), t.Value(S(500)));
        t.Start(S(500));
        Assert.Equal(S(40), t.Value(S(510)));
        Assert.False(t.IsDone(S(549)));
        Assert.True(t.IsDone(S(550)));
        Assert.Equal(TimeSpan.Zero, t.Value(S(999)));
    }

    [Fact]
    public void Reset_goes_back_to_the_full_duration()
    {
        var t = new IslandTimer(TimerKind.Countdown, S(60));
        t.Start(S(0));
        t.Reset();
        Assert.False(t.Running || t.Active);
        Assert.Equal(S(60), t.Value(S(30)));
    }

    [Fact]
    public void Adding_time_grows_the_total_and_never_goes_below_zero()
    {
        var t = new IslandTimer(TimerKind.Countdown, S(60));
        t.Start(S(0));
        t.Add(S(120), S(30));
        Assert.Equal(S(150), t.Value(S(30)));
        Assert.Equal(S(180), t.Duration);
        t.Add(S(-1000), S(30));
        Assert.Equal(TimeSpan.Zero, t.Value(S(30)));
        Assert.Equal(TimeSpan.Zero, t.Duration);
    }

    [Fact]
    public void Stopwatch_counts_up_and_ignores_add()
    {
        var w = new IslandTimer(TimerKind.Stopwatch);
        w.Start(S(0));
        Assert.Equal(S(12.5), w.Value(S(12.5)));
        Assert.Equal(12, w.ShownSeconds(S(12.5)));
        w.Add(S(60), S(12.5));
        Assert.Equal(S(12.5), w.Value(S(12.5)));
        Assert.False(w.IsDone(S(9999)));
        Assert.Equal(0, w.Progress(S(5)));
    }

    [Fact]
    public void Shown_seconds_round_up_on_a_countdown()
    {
        var t = new IslandTimer(TimerKind.Countdown, S(60));
        t.Start(S(0));
        Assert.Equal(60, t.ShownSeconds(S(0)));
        Assert.Equal(60, t.ShownSeconds(S(0.3)));
        Assert.Equal(59, t.ShownSeconds(S(1)));
    }

    [Fact]
    public void Next_change_waits_for_the_next_whole_second_and_never_ticks_when_idle()
    {
        var t = new IslandTimer(TimerKind.Countdown, S(60));
        Assert.Null(t.NextChange(S(0)));
        t.Start(S(0));
        Assert.Equal(1.0, t.NextChange(S(0))!.Value.TotalSeconds, 6);
        Assert.Equal(0.7, t.NextChange(S(0.3))!.Value.TotalSeconds, 6);
        var w = new IslandTimer(TimerKind.Stopwatch);
        w.Start(S(0));
        Assert.Equal(0.75, w.NextChange(S(0.25))!.Value.TotalSeconds, 6);
        Assert.InRange(t.NextChange(S(0.3))!.Value.TotalSeconds, 0, 1);
    }
}

[Collection("language")]
public class TimerBoardTests
{
    static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    static (TimerBoard, FakeClock) Make(int minutes = 25)
    {
        L.Use(LanguageChoice.Portuguese);
        var clock = new FakeClock();
        return (new TimerBoard(() => clock.Now, minutes), clock);
    }

    [Fact]
    public void Starts_with_the_last_length_and_at_least_one_minute()
    {
        Assert.Equal(TimeSpan.FromMinutes(25), Make().Item1.Main.Duration);
        Assert.Equal(TimeSpan.FromMinutes(1), Make(0).Item1.Main.Duration);
        Assert.Equal("Timer", Make().Item1.Main.Label);
    }

    [Fact]
    public void Finished_countdowns_are_taken_once_and_extras_leave_the_list()
    {
        var (b, clock) = Make();
        b.Start(S(10));
        Assert.True(b.KeepAndNew());
        Assert.Single(b.Extras);
        b.Start(S(30));
        clock.Advance(10);
        var done = b.TakeFinished();
        Assert.Single(done);
        Assert.Empty(b.Extras);
        Assert.Empty(b.TakeFinished());
        clock.Advance(20);
        Assert.Same(b.Main, Assert.Single(b.TakeFinished()));
        Assert.False(b.Main.Active);
        Assert.False(b.AnyRunning);
        Assert.Null(b.NextChange());
    }

    [Fact]
    public void Keep_and_new_needs_an_active_main_timer()
    {
        var (b, _) = Make();
        Assert.False(b.KeepAndNew());
        Assert.Empty(b.Extras);
    }

    [Fact]
    public void Soonest_prefers_running_then_the_one_ending_first()
    {
        var (b, clock) = Make();
        Assert.Null(b.Soonest());
        b.Start(S(300));
        b.KeepAndNew();
        var first = b.Extras[0];
        b.Start(S(100));
        Assert.Same(b.Main, b.Soonest());
        b.Main.Pause(clock.Now);
        Assert.Same(first, b.Soonest());
    }

    [Fact]
    public void Focus_is_running_only_while_a_focus_block_runs()
    {
        var (b, clock) = Make();
        b.Start(S(60), TimerBoard.BreakLabel);
        Assert.False(b.FocusRunning);
        b.Start(S(60), TimerBoard.FocusLabel, focus: true);
        Assert.True(b.FocusRunning);
        b.Main.Pause(clock.Now);
        Assert.False(b.FocusRunning);
    }

    [Fact]
    public void Next_change_is_the_soonest_of_all_running()
    {
        var (b, clock) = Make();
        b.Start(S(60));
        clock.Advance(0.4);
        b.Stopwatch.Start(clock.Now);
        clock.Advance(0.1);
        // countdown changes in 0.5 s, the stopwatch in 0.9 s
        Assert.Equal(0.5, b.NextChange()!.Value.TotalSeconds, 6);
    }
}

public class FocusDndTests
{
    [Fact]
    public void Turns_on_and_gives_back()
    {
        var (set, held) = FocusDnd.Decide(want: true, wasOn: null, dndOn: false);
        Assert.Equal(true, set);
        Assert.Equal(false, held);
        (set, held) = FocusDnd.Decide(want: true, wasOn: held, dndOn: true);
        Assert.Null(set);
        (set, held) = FocusDnd.Decide(want: false, wasOn: held, dndOn: true);
        Assert.Equal(false, set);
        Assert.Null(held);
    }

    [Fact]
    public void Leaves_it_on_when_it_was_already_on()
    {
        var (set, held) = FocusDnd.Decide(true, null, dndOn: true);
        Assert.Null(set);
        Assert.Equal(true, held);
        (set, held) = FocusDnd.Decide(false, held, dndOn: true);
        Assert.Null(set);
        Assert.Null(held);
    }

    [Fact]
    public void Does_not_fight_you_switching_it_off_during_focus()
    {
        var (_, held) = FocusDnd.Decide(true, null, dndOn: false);
        // you turned it off by hand: focus keeps holding, does not turn it back on
        var (set, stillHeld) = FocusDnd.Decide(true, held, dndOn: false);
        Assert.Null(set);
        Assert.Equal(held, stillHeld);
        (set, _) = FocusDnd.Decide(false, held, dndOn: false);
        Assert.Null(set);
    }
}
