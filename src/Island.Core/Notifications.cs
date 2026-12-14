// SPDX-License-Identifier: GPL-3.0-or-later
// Platform-free pieces of the notifications feature: per-app rules
// (normal | mute | pin), the list of apps that ever notified, the history kept
// from Windows' notification list (dedupe by id, trimming, withdrawn items)
// and what a new notification turns into on the island.

namespace Island.Core;

/// <summary>Normal: banner. Mute: history only. Pin: the banner stays until clicked.</summary>
public enum AppRule { Normal, Mute, Pin }

public static class AppRules
{
    public const int MaxSeenApps = 30;

    public static string Key(AppRule rule) => rule switch
    {
        AppRule.Mute => "mute",
        AppRule.Pin => "pin",
        _ => "normal",
    };

    /// <summary>The rule for an app; anything unknown or missing is Normal.</summary>
    public static AppRule For(IReadOnlyDictionary<string, string>? rules, string? app)
    {
        if (string.IsNullOrEmpty(app) || rules is null || !rules.TryGetValue(app, out var r))
            return AppRule.Normal;
        return r switch
        {
            "mute" => AppRule.Mute,
            "pin" => AppRule.Pin,
            _ => AppRule.Normal,
        };
    }

    /// <summary>Store a rule; Normal removes the entry so the file stays small.</summary>
    public static void Set(IDictionary<string, string> rules, string app, AppRule rule)
    {
        if (string.IsNullOrEmpty(app))
            return;
        if (rule == AppRule.Normal)
            rules.Remove(app);
        else
            rules[app] = Key(rule);
    }

    /// <summary>Apps that ever notified, newest first, for the settings list.</summary>
    public static List<string> Remember(IReadOnlyList<string> seen, string? app, int max = MaxSeenApps)
    {
        if (string.IsNullOrEmpty(app))
            return seen.ToList();
        return seen.Where(a => a != app).Prepend(app).Take(max).ToList();
    }
}

/// <summary>One notification as the island keeps it.</summary>
public sealed record NotificationItem(uint Id, string App, string Title, string Body, DateTimeOffset Time)
{
    /// <summary>Toast id on the island, so a withdrawn notification leaves the pill too.</summary>
    public string ToastId => $"notif-{Id}";

    /// <summary>Banner subtitle: "App · body", or just the app.</summary>
    public string Subtitle => Body.Length == 0 ? App : App.Length > 0 && App != Title ? $"{App} · {Body}" : Body;
}

/// <summary>What changed between two reads of Windows' notification list.</summary>
public sealed record NotificationDiff(IReadOnlyList<NotificationItem> Added, IReadOnlyList<NotificationItem> Removed)
{
    public bool Empty => Added.Count == 0 && Removed.Count == 0;
}

public sealed class NotificationHistory
{
    public const int MaxItems = 40;

    readonly List<NotificationItem> _items = new();
    readonly HashSet<uint> _known = new();
    bool _primed;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<NotificationItem> Items => _items;

    public int Unread { get; private set; }

    /// <summary>
    /// Take the full list Windows has now. The first read only fills the
    /// history (no banners for what was already there); later reads report the
    /// new ids as <see cref="NotificationDiff.Added"/> and the ones the app or
    /// the user withdrew as <see cref="NotificationDiff.Removed"/>.
    /// </summary>
    public NotificationDiff Sync(IEnumerable<NotificationItem> current)
    {
        var now = current.GroupBy(n => n.Id).Select(g => g.First()).ToList();
        var ids = now.Select(n => n.Id).ToHashSet();
        var added = new List<NotificationItem>();
        var removed = _items.Where(i => !ids.Contains(i.Id)).ToList();
        _items.RemoveAll(i => !ids.Contains(i.Id));

        var fresh = now.Where(n => !_known.Contains(n.Id)).OrderByDescending(n => n.Time).ToList();
        if (fresh.Count > 0)
        {
            _items.AddRange(fresh);
            _items.Sort((a, b) => b.Time.CompareTo(a.Time));
            if (_items.Count > MaxItems)
                _items.RemoveRange(MaxItems, _items.Count - MaxItems);
            if (_primed)
            {
                // a burst older than everything kept is trimmed away: no banner for it either
                added.AddRange(fresh.Where(_items.Contains));
                Unread += added.Count;
            }
        }
        _known.Clear();
        _known.UnionWith(ids);
        _primed = true;
        Unread = Math.Min(Unread, _items.Count);
        return new NotificationDiff(added, removed);
    }

    /// <summary>Drop one item (dismissed on the island); it does not come back on the next read.</summary>
    public bool Remove(uint id)
    {
        var gone = _items.RemoveAll(i => i.Id == id) > 0;
        Unread = Math.Min(Unread, _items.Count);
        return gone;
    }

    public void Clear()
    {
        _items.Clear();
        Unread = 0;
    }

    /// <summary>Forget everything, including what was seen (the feature was switched off).</summary>
    public void Reset()
    {
        Clear();
        _known.Clear();
        _primed = false;
    }

    public void MarkRead() => Unread = 0;
}

/// <summary>How a new notification shows on the island.</summary>
public enum BannerKind { None, Banner, Sticky }

public static class NotificationPolicy
{
    public const int MinPollSeconds = 2;
    public const int MaxPollSeconds = 60;

    public static BannerKind Banner(bool enabled, bool banners, bool doNotDisturb, AppRule rule)
    {
        if (!enabled || !banners || doNotDisturb || rule == AppRule.Mute)
            return BannerKind.None; // still in the history, just no banner
        return rule == AppRule.Pin ? BannerKind.Sticky : BannerKind.Banner;
    }

    /// <summary>The polling interval, never tighter than 2 s.</summary>
    public static TimeSpan PollInterval(int seconds) =>
        TimeSpan.FromSeconds(Math.Clamp(seconds, MinPollSeconds, MaxPollSeconds));

    /// <summary>Lines of a toast's text in one line each: no stray line breaks.</summary>
    public static string OneLine(string? s) =>
        string.Join(' ', (s ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>"agora", "5 min", "2 h", or a short date.</summary>
    public static string Ago(DateTimeOffset time, DateTimeOffset now)
    {
        var d = now - time;
        if (d < TimeSpan.FromMinutes(1))
            return L.T("agora");
        if (d < TimeSpan.FromHours(1))
            return L.F("{n} min", ("n", (int)d.TotalMinutes));
        if (d < TimeSpan.FromDays(1))
            return L.F("{n} h", ("n", (int)d.TotalHours));
        return Format.ShortDate(time.LocalDateTime);
    }
}
