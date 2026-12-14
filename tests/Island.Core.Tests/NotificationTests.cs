// SPDX-License-Identifier: GPL-3.0-or-later

using Island.Core;

namespace Island.Core.Tests;

public class AppRulesTests
{
    [Fact]
    public void Unknown_or_missing_rules_are_normal()
    {
        var rules = new Dictionary<string, string> { ["Teams"] = "mute", ["WhatsApp"] = "pin", ["Mail"] = "loud" };
        Assert.Equal(AppRule.Mute, AppRules.For(rules, "Teams"));
        Assert.Equal(AppRule.Pin, AppRules.For(rules, "WhatsApp"));
        Assert.Equal(AppRule.Normal, AppRules.For(rules, "Mail"));
        Assert.Equal(AppRule.Normal, AppRules.For(rules, "Slack"));
        Assert.Equal(AppRule.Normal, AppRules.For(rules, ""));
        Assert.Equal(AppRule.Normal, AppRules.For(null, "Teams"));
    }

    [Fact]
    public void Setting_normal_removes_the_entry()
    {
        var rules = new Dictionary<string, string>();
        AppRules.Set(rules, "Teams", AppRule.Pin);
        Assert.Equal("pin", rules["Teams"]);
        AppRules.Set(rules, "Teams", AppRule.Mute);
        Assert.Equal("mute", rules["Teams"]);
        AppRules.Set(rules, "Teams", AppRule.Normal);
        Assert.Empty(rules);
        AppRules.Set(rules, "", AppRule.Mute);
        Assert.Empty(rules);
    }

    [Fact]
    public void Seen_apps_newest_first_without_repeats_and_capped()
    {
        Assert.Equal(["B", "A"], AppRules.Remember(["A"], "B"));
        Assert.Equal(["A", "B"], AppRules.Remember(["B", "A"], "A"));
        Assert.Equal(["A"], AppRules.Remember(["A"], ""));
        Assert.Equal(["C", "A"], AppRules.Remember(["A", "B"], "C", max: 2));
    }
}

public class NotificationHistoryTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    static NotificationItem N(uint id, int minute = 0, string app = "Teams") =>
        new(id, app, $"t{id}", "", T0.AddMinutes(minute));

    [Fact]
    public void First_read_fills_the_history_without_banners()
    {
        var h = new NotificationHistory();
        var diff = h.Sync([N(1, 1), N(2, 2)]);
        Assert.True(diff.Empty);
        Assert.Equal([2u, 1u], h.Items.Select(i => i.Id));
        Assert.Equal(0, h.Unread);
    }

    [Fact]
    public void Later_reads_report_new_ones_once()
    {
        var h = new NotificationHistory();
        h.Sync([N(1, 1)]);
        var diff = h.Sync([N(1, 1), N(2, 2)]);
        Assert.Equal([2u], diff.Added.Select(i => i.Id));
        Assert.Equal(1, h.Unread);
        Assert.True(h.Sync([N(1, 1), N(2, 2)]).Empty); // same list again: nothing new
        Assert.True(h.Sync([N(2, 2), N(2, 2), N(1, 1)]).Empty); // duplicates collapse
        Assert.Equal(2, h.Items.Count);
        h.MarkRead();
        Assert.Equal(0, h.Unread);
    }

    [Fact]
    public void Withdrawn_notifications_leave_the_history()
    {
        var h = new NotificationHistory();
        h.Sync([N(1, 1), N(2, 2)]);
        var diff = h.Sync([N(2, 2)]);
        Assert.Equal([1u], diff.Removed.Select(i => i.Id));
        Assert.Equal([2u], h.Items.Select(i => i.Id));
    }

    [Fact]
    public void Dismissed_items_do_not_come_back_while_windows_still_lists_them()
    {
        var h = new NotificationHistory();
        h.Sync([N(1, 1)]);
        Assert.True(h.Remove(1));
        Assert.False(h.Remove(1));
        Assert.True(h.Sync([N(1, 1)]).Empty);
        Assert.Empty(h.Items);
    }

    [Fact]
    public void History_is_trimmed_to_the_newest()
    {
        var h = new NotificationHistory();
        var many = Enumerable.Range(1, NotificationHistory.MaxItems + 10).Select(i => N((uint)i, i)).ToList();
        h.Sync(many);
        Assert.Equal(NotificationHistory.MaxItems, h.Items.Count);
        Assert.Equal((uint)(NotificationHistory.MaxItems + 10), h.Items[0].Id);
        // the trimmed ones are still in Windows' list: they are not new on the next read
        var diff = h.Sync(many.Append(N(999, 999)));
        Assert.Equal([999u], diff.Added.Select(i => i.Id));
        Assert.Equal(NotificationHistory.MaxItems, h.Items.Count);
    }

    [Fact]
    public void Reset_starts_over_quietly()
    {
        var h = new NotificationHistory();
        h.Sync([N(1, 1)]);
        h.Reset();
        Assert.True(h.Sync([N(1, 1), N(2, 2)]).Empty);
        Assert.Equal(2, h.Items.Count);
    }

    [Fact]
    public void Subtitle_joins_app_and_body()
    {
        Assert.Equal("Teams · oi", new NotificationItem(1, "Teams", "Ana", "oi", T0).Subtitle);
        Assert.Equal("oi", new NotificationItem(1, "Ana", "Ana", "oi", T0).Subtitle);
        Assert.Equal("Teams", new NotificationItem(1, "Teams", "Ana", "", T0).Subtitle);
        Assert.Equal("notif-7", new NotificationItem(7, "", "", "", T0).ToastId);
    }
}

[Collection("language")]
public class NotificationPolicyTests
{
    [Theory]
    [InlineData(true, true, false, AppRule.Normal, BannerKind.Banner)]
    [InlineData(true, true, false, AppRule.Pin, BannerKind.Sticky)]
    [InlineData(true, true, false, AppRule.Mute, BannerKind.None)]
    [InlineData(true, true, true, AppRule.Pin, BannerKind.None)]
    [InlineData(true, false, false, AppRule.Normal, BannerKind.None)]
    [InlineData(false, true, false, AppRule.Normal, BannerKind.None)]
    public void Banner_follows_switches_dnd_and_rule(bool enabled, bool banners, bool dnd, AppRule rule, BannerKind want) =>
        Assert.Equal(want, NotificationPolicy.Banner(enabled, banners, dnd, rule));

    [Fact]
    public void Polling_is_never_tighter_than_two_seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), NotificationPolicy.PollInterval(0));
        Assert.Equal(TimeSpan.FromSeconds(5), NotificationPolicy.PollInterval(5));
        Assert.Equal(TimeSpan.FromSeconds(60), NotificationPolicy.PollInterval(9999));
    }

    [Fact]
    public void Text_is_one_line()
    {
        Assert.Equal("a b c", NotificationPolicy.OneLine(" a\r\n b \n\nc "));
        Assert.Equal("", NotificationPolicy.OneLine(null));
    }

    [Fact]
    public void Time_ago_reads_well()
    {
        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        L.Use(LanguageChoice.Portuguese);
        Assert.Equal("agora", NotificationPolicy.Ago(now.AddSeconds(-20), now));
        Assert.Equal("5 min", NotificationPolicy.Ago(now.AddMinutes(-5), now));
        Assert.Equal("3 h", NotificationPolicy.Ago(now.AddHours(-3), now));
        L.Use(LanguageChoice.English);
        Assert.Equal("now", NotificationPolicy.Ago(now, now));
        L.Use(LanguageChoice.Portuguese);
    }
}
