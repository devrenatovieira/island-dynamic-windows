// SPDX-License-Identifier: GPL-3.0-or-later
// Platform-free pieces of "Reuniões": which calendar event to announce and its
// video-call link, and the privacy indicator (who holds the microphone or the
// camera, read from the names Windows gives in the CapabilityAccessManager
// consent store, and how long the call has been going).

using System.Text.RegularExpressions;

namespace Island.Core;

/// <summary>A calendar event as the island needs it.</summary>
public sealed record MeetingEvent(string Id, string Summary, DateTimeOffset Start, DateTimeOffset End, string? Location = null, string? Details = null, string? Link = null);

public static partial class Meetings
{
    public const string Accent = "#0a84ff";

    // Meet, Teams, Zoom (also Zoom's vanity sub-domains), Jitsi and Webex
    [GeneratedRegex("""https://meet\.google\.com/[a-z0-9-]+|https://teams\.microsoft\.com/l/meetup-join/[^\s<>"']+|https://teams\.live\.com/meet/[^\s<>"']+|https://(?:[a-z0-9-]+\.)?zoom\.us/(?:j|my|w)/[^\s<>"']+|https://meet\.jit\.si/[^\s<>"']+|https://[a-z0-9-]+\.webex\.com/[^\s<>"']+""", RegexOptions.IgnoreCase)]
    private static partial Regex LinkRegex();

    [GeneratedRegex("""[).,;>\]]+$""")]
    private static partial Regex TrailingPunctuation();

    /// <summary>The first video-call link in any of the texts, or null.</summary>
    public static string? FindLink(params string?[] texts)
    {
        foreach (var text in texts)
        {
            if (string.IsNullOrEmpty(text))
                continue;
            var m = LinkRegex().Match(text);
            if (m.Success)
                return TrailingPunctuation().Replace(m.Value, "");
        }
        return null;
    }

    /// <summary>
    /// The event to show now: started less than a minute ago or starting within
    /// <paramref name="leadMinutes"/>; all-day events (24 h or longer) are skipped.
    /// </summary>
    public static MeetingEvent? Upcoming(IEnumerable<MeetingEvent> events, DateTimeOffset now, int leadMinutes)
    {
        MeetingEvent? best = null;
        foreach (var e in events)
        {
            if (e.End - e.Start >= TimeSpan.FromHours(24))
                continue;
            if (e.Start - now > TimeSpan.FromMinutes(leadMinutes) || now - e.Start > TimeSpan.FromMinutes(1))
                continue;
            if (best is null || e.Start < best.Start)
                best = e;
        }
        return best;
    }

    /// <summary>Whole minutes until <paramref name="start"/> (rounded up), 0 once it began.</summary>
    public static int MinutesUntil(DateTimeOffset start, DateTimeOffset now) =>
        Math.Max(0, (int)Math.Ceiling((start - now).TotalMinutes));

    /// <summary>"Daily em 5 min", "Daily agora".</summary>
    public static string Text(string? summary, int minutes)
    {
        var name = string.IsNullOrWhiteSpace(summary) ? L.T("Reunião") : summary.Trim();
        return minutes > 0
            ? L.F("{meeting} em {m} min", ("meeting", name), ("m", minutes))
            : L.F("{meeting} agora", ("meeting", name));
    }

    /// <summary>
    /// How long to sleep before looking again: often while a meeting is near, else
    /// until the next one enters the lead time, and never more than <paramref name="max"/>.
    /// </summary>
    public static TimeSpan NextWake(IEnumerable<MeetingEvent> events, DateTimeOffset now, int leadMinutes, bool showing, TimeSpan tick, TimeSpan max)
    {
        if (showing)
            return tick;
        var sleep = max;
        foreach (var e in events)
        {
            var t = e.Start - TimeSpan.FromMinutes(leadMinutes) - now;
            if (t > TimeSpan.Zero && t < sleep)
                sleep = t;
        }
        return sleep < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : sleep;
    }
}

public enum PrivacyKind { Microphone, Camera }

/// <summary>Who holds the microphone and the camera right now (distinct app names).</summary>
public sealed record PrivacyState(IReadOnlyList<string> Microphone, IReadOnlyList<string> Camera)
{
    public static readonly PrivacyState None = new([], []);

    public const string MicColor = "#ff9f0a";
    public const string CameraColor = "#30d158";

    public bool Any => Microphone.Count > 0 || Camera.Count > 0;

    /// <summary>Both at once reads as a call; one alone as recording.</summary>
    public bool Both => Microphone.Count > 0 && Camera.Count > 0;

    /// <summary>In use, microphone first.</summary>
    public IReadOnlyList<PrivacyKind> Kinds =>
        [.. Microphone.Count > 0 ? [PrivacyKind.Microphone] : Array.Empty<PrivacyKind>(), .. Camera.Count > 0 ? [PrivacyKind.Camera] : Array.Empty<PrivacyKind>()];

    /// <summary>Text next to the dots: the microphone app's name ("Zoom +1"), else the camera's.</summary>
    public string Text
    {
        get
        {
            var list = Microphone.Count > 0 ? Microphone : Camera;
            if (list.Count == 0)
                return "";
            var first = list[0].Length > 0 ? list[0] : (Microphone.Count > 0 ? L.T("Microfone") : L.T("Câmera"));
            return list.Count > 1 ? $"{first} +{list.Count - 1}" : first;
        }
    }

    /// <summary>Same apps in use (order kept): nothing to redraw.</summary>
    public bool SameAs(PrivacyState other) =>
        Microphone.SequenceEqual(other.Microphone) && Camera.SequenceEqual(other.Camera);
}

public static class CapabilityApps
{
    static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zoom"] = "Zoom",
        ["ms-teams"] = "Teams",
        ["teams"] = "Teams",
        ["msteams"] = "Teams",
        ["microsoftteams"] = "Teams",
        ["chrome"] = "Chrome",
        ["msedge"] = "Edge",
        ["msedgewebview2"] = "Edge",
        ["firefox"] = "Firefox",
        ["opera"] = "Opera",
        ["brave"] = "Brave",
        ["discord"] = "Discord",
        ["slack"] = "Slack",
        ["skype"] = "Skype",
        ["skypeapp"] = "Skype",
        ["obs64"] = "OBS Studio",
        ["obs32"] = "OBS Studio",
        ["webex"] = "Webex",
        ["ciscocollabhost"] = "Webex",
        ["windowscamera"] = "Câmera do Windows",
        ["windowssoundrecorder"] = "Gravador de Som",
        ["telegram"] = "Telegram",
        ["whatsapp"] = "WhatsApp",
    };

    /// <summary>
    /// A readable app name from a consent-store key: "C:#Program Files#Zoom#bin#Zoom.exe" → Zoom;
    /// "Microsoft.WindowsCamera_8wekyb3d8bbwe" → Câmera do Windows; "Unknown.App_abc" → App.
    /// </summary>
    public static string DisplayName(string? keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName))
            return "";
        var s = keyName.Trim();
        if (s.Contains('#'))
        {
            // a desktop program: its full path with '\' written as '#'
            s = s.Split('#', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? s;
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                s = s[..^4];
        }
        else
        {
            // a Store app: "Publisher.Name_publisherhash"
            var underscore = s.LastIndexOf('_');
            if (underscore > 0)
                s = s[..underscore];
        }
        if (Known.TryGetValue(s, out var known))
            return Translate(known);
        var last = s.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? s;
        if (Known.TryGetValue(last, out known))
            return Translate(known);
        return last.Length > 0 ? char.ToUpperInvariant(last[0]) + last[1..] : s;
    }

    static string Translate(string name) => name switch
    {
        "Câmera do Windows" => L.T("Câmera do Windows"),
        "Gravador de Som" => L.T("Gravador de Som"),
        _ => name,
    };

    /// <summary>
    /// Windows writes LastUsedTimeStart when an app opens the device and
    /// LastUsedTimeStop when it lets go: a start with a zero stop is in use now.
    /// </summary>
    public static bool InUse(object? start, object? stop) =>
        ToLong(stop) is 0 && ToLong(start) is > 0;

    static long? ToLong(object? v) => v switch
    {
        long l => l,
        int i => i,
        byte[] { Length: 8 } b => BitConverter.ToInt64(b),
        _ => null,
    };

    /// <summary>Distinct names, first seen first, empty names dropped.</summary>
    public static IReadOnlyList<string> Distinct(IEnumerable<string> names) =>
        names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>
/// When the current call started. A call that drops for less than the grace
/// time (an app reopening its stream) keeps its start.
/// </summary>
public readonly record struct CallClock(DateTimeOffset? Start, DateTimeOffset? EndedAt)
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    public CallClock Next(bool active, DateTimeOffset now)
    {
        if (active)
        {
            if (Start is not null && (EndedAt is null || now - EndedAt <= Grace))
                return new(Start, null);
            return new(now, null);
        }
        if (Start is null)
            return default;
        return new(Start, EndedAt ?? now);
    }

    /// <summary>Time on the call, or null with no call going.</summary>
    public TimeSpan? Elapsed(DateTimeOffset now) => Start is { } s && EndedAt is null ? now - s : null;
}
