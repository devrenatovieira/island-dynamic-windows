// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.RegularExpressions;
using Island.Core;

namespace Island.Core.Tests;

public class SpringTests
{
    [Fact]
    public void Settles_on_target()
    {
        var s = new Spring(0, SpringParams.Normal) { Target = 100 };
        for (var i = 0; i < 240 && !s.Settled; i++)
            s.Step(1 / 60.0);
        Assert.True(s.Settled);
        Assert.Equal(100, s.Value);
    }

    [Fact]
    public void Bouncy_spring_overshoots_then_returns()
    {
        var s = new Spring(0, SpringParams.Normal) { Target = 100 };
        var max = 0.0;
        for (var i = 0; i < 240; i++)
        {
            s.Step(1 / 60.0);
            max = Math.Max(max, s.Value);
        }
        Assert.True(max > 100, "damping ratio < 1 must overshoot a little");
        Assert.True(max < 120, "but not wildly");
        Assert.Equal(100, s.Value);
    }

    [Fact]
    public void Retarget_keeps_velocity()
    {
        var s = new Spring(0, SpringParams.Normal) { Target = 100 };
        s.Step(0.05);
        var v = s.Velocity;
        s.Target = 200;
        Assert.Equal(v, s.Velocity);
    }

    [Fact]
    public void A_stalled_frame_does_not_fling()
    {
        var s = new Spring(0, SpringParams.Snappy) { Target = 100 };
        s.Step(5); // the app was frozen for 5 s
        Assert.InRange(s.Value, 0, 130);
    }

    [Fact]
    public void Set_jumps_when_immediate()
    {
        var set = new SpringSet(SpringParams.Normal, ("w", 10), ("h", 10));
        set.SetTargets(new Dictionary<string, double> { ["w"] = 50, ["h"] = 30 }, immediate: true);
        Assert.Equal(50, set["w"]);
        Assert.True(set.Settled);
    }
}

public class ActivityBoardTests
{
    sealed record A(string Id, int Priority) : IActivity;

    [Fact]
    public void Highest_priority_leads_and_second_is_the_bubble()
    {
        var b = new ActivityBoard<A>();
        b.Set(new A("media", Priorities.Media));
        b.Set(new A("ai", Priorities.AiWaiting));
        b.Set(new A("timer", Priorities.Timer));
        Assert.Equal("ai", b.Top!.Id);
        Assert.Equal("timer", b.Second!.Id);
    }

    [Fact]
    public void Ties_keep_the_older_activity_on_the_pill()
    {
        var b = new ActivityBoard<A>();
        b.Set(new A("one", 40));
        b.Set(new A("two", 40));
        Assert.Equal("one", b.Top!.Id);
        b.Set(new A("one", 40)); // replacing keeps its place
        Assert.Equal("one", b.Top!.Id);
    }

    [Fact]
    public void Remove_raises_changed_only_when_present()
    {
        var b = new ActivityBoard<A>();
        var n = 0;
        b.Changed += () => n++;
        b.Set(new A("x", 1));
        Assert.True(b.Remove("x"));
        Assert.False(b.Remove("x"));
        Assert.Equal(2, n);
        Assert.Null(b.Top);
    }
}

public class ToastQueueTests
{
    static Toast Banner(string? id = null, bool sticky = false) => new() { Id = id, Kind = ToastKind.Banner, Title = id ?? "", Sticky = sticky };
    static Toast Osd(string id = "volume") => new() { Id = id, Kind = ToastKind.Osd };

    [Fact]
    public void First_toast_shows_and_gets_a_default_duration()
    {
        var q = new ToastQueue();
        var t = Banner("a");
        Assert.Equal(ToastOutcome.Shown, q.Push(t, expanded: false));
        Assert.Equal(TimeSpan.FromSeconds(4), t.Duration);
    }

    [Fact]
    public void Same_id_updates_in_place()
    {
        var q = new ToastQueue();
        q.Push(Banner("a"), false);
        Assert.Equal(ToastOutcome.Updated, q.Push(Banner("a"), false));
        Assert.Empty(q.Waiting);
    }

    [Fact]
    public void Osd_replaces_osd_but_banners_queue()
    {
        var q = new ToastQueue();
        q.Push(Osd("volume"), false);
        Assert.Equal(ToastOutcome.Shown, q.Push(Osd("brightness"), false));
        Assert.Equal("brightness", q.Current!.Id);
        Assert.Equal(ToastOutcome.Queued, q.Push(Banner("n1"), false));
        Assert.Equal("n1", q.Next()!.Id);
    }

    [Fact]
    public void Open_island_drops_osd_and_queues_banners()
    {
        var q = new ToastQueue();
        Assert.Equal(ToastOutcome.Dropped, q.Push(Osd(), expanded: true));
        Assert.Equal(ToastOutcome.Queued, q.Push(Banner("b"), expanded: true));
        Assert.Null(q.Current);
        Assert.Equal("b", q.Next()!.Id);
    }

    [Fact]
    public void Sticky_jumps_the_line_and_remove_withdraws()
    {
        var q = new ToastQueue();
        q.Push(Banner("now"), false);
        q.Push(Banner("later"), false);
        q.Push(Banner("ask", sticky: true), false);
        Assert.Equal("ask", q.Waiting[0].Id);
        Assert.True(q.Has("later"));
        Assert.False(q.Remove("later"));
        Assert.False(q.Has("later"));
        Assert.True(q.Remove("now"));
        Assert.Null(q.Current);
    }
}

public class SettingsTests
{
    [Fact]
    public void Round_trips_and_survives_a_damaged_file()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "settings.json");
        var store = new SettingsStore(path);
        IslandSettings? seen = null;
        store.Changed += s => seen = s;
        store.Update(s => { s.UserName = "Ana"; s.Theme = IslandTheme.Glass; });
        Assert.NotNull(seen);
        var again = new SettingsStore(path);
        Assert.Equal("Ana", again.Current.UserName);
        Assert.Equal(IslandTheme.Glass, again.Current.Theme);
        Assert.Contains("\"Glass\"", File.ReadAllText(path));

        File.WriteAllText(path, "{ not json");
        var fresh = new SettingsStore(path);
        Assert.Equal("", fresh.Current.UserName);
        Assert.True(File.Exists(path + ".bad"));
        dir.Delete(true);
    }

    [Fact]
    public void An_older_file_gets_the_clipboard_tab_once()
    {
        var dir = Directory.CreateTempSubdirectory();
        var path = Path.Combine(dir.FullName, "settings.json");
        File.WriteAllText(path, """{ "Tabs": ["home", "timers", "media"] }""");
        var store = new SettingsStore(path);
        Assert.Equal(["home", "timers", "clipboard", "media"], store.Current.Tabs);
        Assert.Equal(IslandSettings.CurrentVersion, store.Current.Version);

        // taken out by hand later: it stays out
        store.Update(s => s.Tabs.Remove("clipboard"));
        Assert.DoesNotContain("clipboard", new SettingsStore(path).Current.Tabs);
        dir.Delete(true);
    }

    [Fact]
    public void New_settings_list_the_clipboard_tab_after_timers()
    {
        var s = new IslandSettings();
        s.Migrate();
        Assert.Equal(1, s.Tabs.Count(t => t == "clipboard"));
        Assert.Equal(s.Tabs.IndexOf("timers") + 1, s.Tabs.IndexOf("clipboard"));
    }
}

[Collection("language")]
public class LTests
{
    [Fact]
    public void Translates_and_falls_back()
    {
        L.Use(LanguageChoice.English);
        Assert.Equal("Home", L.T("Início"));
        Assert.Equal("não traduzido", L.T("não traduzido"));
        Assert.Equal("Hi, Ana", L.F("Olá, {name}", ("name", "Ana")));
        L.Use(LanguageChoice.Portuguese);
        Assert.Equal("Início", L.T("Início"));
    }

    [Fact]
    public void Every_english_key_is_used_in_the_source()
    {
        var root = FindRepoRoot();
        var code = string.Join("\n", Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !f.EndsWith("Strings.En.cs") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText));
        var unused = L.EnglishTable.Keys.Where(k => !code.Contains(Escape(k))).ToList();
        Assert.True(unused.Count == 0, "unused translations: " + string.Join(" | ", unused));
    }

    // a key appears in C# with quotes escaped
    static string Escape(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "IslandDynamic.slnx")))
            d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}

[Collection("language")]
public class FormatTests
{
    [Theory]
    [InlineData(3 * 3600 + 15 * 60, "3h15")]
    [InlineData(3600, "1h00")]
    [InlineData(59 * 60 + 30, "59m")]
    [InlineData(40, "40s")]
    [InlineData(0, "0s")]
    public void Countdown(int seconds, string expected) =>
        Assert.Equal(expected, Format.Countdown(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Duration() =>
        Assert.Equal(("3:07", "1:02:45"), (Format.Duration(TimeSpan.FromSeconds(187)), Format.Duration(TimeSpan.FromSeconds(3765))));

    [Fact]
    public void Clock()
    {
        L.Use(LanguageChoice.Portuguese);
        Assert.Equal("09:05", Format.Clock(new DateTime(2026, 12, 14, 9, 5, 0), h24: true));
        Assert.Matches(new Regex("^9:05"), Format.Clock(new DateTime(2026, 12, 14, 9, 5, 0), h24: false));
    }
}

public class CoverColorTests
{
    static byte[] Fill(int pixels, byte r, byte g, byte b, byte a = 255)
    {
        var px = new byte[pixels * 4];
        for (var i = 0; i < px.Length; i += 4)
        {
            px[i] = b;
            px[i + 1] = g;
            px[i + 2] = r;
            px[i + 3] = a;
        }
        return px;
    }

    [Fact]
    public void Picks_the_colour_of_a_red_cover()
    {
        Assert.Equal("#e01e1e", CoverColor.Pick(Fill(16, 224, 30, 30)));
    }

    [Fact]
    public void Lifts_a_dark_colour_so_it_shows_on_black()
    {
        var hex = CoverColor.Pick(Fill(16, 0, 60, 120))!;
        Assert.Equal(200, Convert.ToInt32(hex[5..7], 16));
    }

    [Fact]
    public void Grey_black_white_and_transparent_covers_have_no_accent()
    {
        Assert.Null(CoverColor.Pick(Fill(16, 128, 128, 128)));
        Assert.Null(CoverColor.Pick(Fill(16, 5, 5, 5)));
        Assert.Null(CoverColor.Pick(Fill(16, 250, 250, 250)));
        Assert.Null(CoverColor.Pick(Fill(16, 255, 0, 0, a: 0)));
        Assert.Null(CoverColor.Pick([]));
    }

    [Fact]
    public void Colour_wins_over_a_grey_background()
    {
        var px = Fill(100, 120, 120, 120).Concat(Fill(10, 30, 200, 60)).ToArray();
        Assert.Equal("#1ec83c", CoverColor.Pick(px));
    }
}

public class MediaTests
{
    [Theory]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Media Player")]
    [InlineData("msedge.exe", "Edge")]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe", "VLC")]
    [InlineData("chrome", "Chrome")]
    [InlineData("someplayer.exe", "Someplayer")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Player_names_read_well(string? id, string want) => Assert.Equal(want, MediaApp.DisplayName(id));

    [Fact]
    public void Position_moves_on_while_playing_and_stops_at_the_end()
    {
        var at = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var end = TimeSpan.FromMinutes(3);
        Assert.Equal(TimeSpan.FromSeconds(70), Timeline.Position(TimeSpan.FromSeconds(60), at, at.AddSeconds(10), true, 1, end));
        Assert.Equal(TimeSpan.FromSeconds(60), Timeline.Position(TimeSpan.FromSeconds(60), at, at.AddSeconds(10), false, 1, end));
        Assert.Equal(TimeSpan.FromSeconds(80), Timeline.Position(TimeSpan.FromSeconds(60), at, at.AddSeconds(10), true, 2, end));
        Assert.Equal(end, Timeline.Position(TimeSpan.FromSeconds(170), at, at.AddSeconds(60), true, 1, end));
        Assert.Equal(TimeSpan.Zero, Timeline.Position(TimeSpan.FromSeconds(-5), at, at, false, 1, end));
    }

    [Fact]
    public void Clock_text()
    {
        Assert.Equal("3:07", Timeline.Clock(TimeSpan.FromSeconds(187)));
        Assert.Equal("0:00", Timeline.Clock(TimeSpan.FromSeconds(-3)));
        Assert.Equal("1:02:03", Timeline.Clock(new TimeSpan(1, 2, 3)));
    }
}

public class ControlsTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Power_actions_need_a_second_click_in_time()
    {
        var gate = new ConfirmGate(TimeSpan.FromSeconds(4));
        Assert.False(gate.Press("shutdown", T0));
        Assert.Equal("shutdown", gate.Armed(T0.AddSeconds(1)));
        Assert.True(gate.Press("shutdown", T0.AddSeconds(2)));
        Assert.Null(gate.Armed(T0.AddSeconds(2)));
    }

    [Fact]
    public void A_late_or_different_second_click_only_arms_again()
    {
        var gate = new ConfirmGate(TimeSpan.FromSeconds(4));
        Assert.False(gate.Press("logout", T0));
        Assert.False(gate.Press("logout", T0.AddSeconds(5)));   // too late: armed again
        Assert.False(gate.Press("restart", T0.AddSeconds(6)));  // another button: arms that one
        Assert.Equal("restart", gate.Armed(T0.AddSeconds(6)));
        gate.Reset();
        Assert.Null(gate.Armed(T0.AddSeconds(6)));
    }

    [Fact]
    public void Power_modes_round_trip_and_cycle()
    {
        foreach (var m in Enum.GetValues<PowerMode>())
            Assert.Equal(m, PowerModes.FromId(PowerModes.ToId(m)));
        Assert.Equal(PowerMode.Balanced, PowerModes.FromId(Guid.NewGuid()));
        Assert.Equal(PowerMode.Performance, PowerModes.Next(PowerMode.Balanced));
        Assert.Equal(PowerMode.Efficiency, PowerModes.Next(PowerMode.Performance));
    }

    [Theory]
    [InlineData("1234567", false)]
    [InlineData("12345678", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Wifi_password_length(string? p, bool ok) => Assert.Equal(ok, WifiRules.ValidPassword(p));

    [Fact]
    public void Wifi_password_limits()
    {
        Assert.True(WifiRules.ValidPassword(new string('a', 63)));
        Assert.True(WifiRules.ValidPassword(new string('a', 64)));   // 64 hex digits = raw key
        Assert.False(WifiRules.ValidPassword(new string('z', 64)));
        Assert.False(WifiRules.ValidPassword(new string('a', 65)));
    }
}
