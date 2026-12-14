// SPDX-License-Identifier: GPL-3.0-or-later
// Platform-free pieces of the music feature: a readable player name from the
// app id Windows gives, and where the song is now between two timeline updates.

namespace Island.Core;

public static class MediaApp
{
    static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["spotify"] = "Spotify",
        ["chrome"] = "Chrome",
        ["msedge"] = "Edge",
        ["firefox"] = "Firefox",
        ["opera"] = "Opera",
        ["brave"] = "Brave",
        ["vlc"] = "VLC",
        ["zunemusic"] = "Media Player",
        ["microsoft.zunemusic"] = "Media Player",
        ["wmplayer"] = "Windows Media Player",
        ["itunes"] = "iTunes",
        ["applemusic"] = "Apple Music",
        ["deezer"] = "Deezer",
        ["tidal"] = "Tidal",
        ["foobar2000"] = "foobar2000",
        ["musicbee"] = "MusicBee",
        ["aimp"] = "AIMP",
    };

    /// <summary>
    /// "Spotify.exe" → Spotify; "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify" → Spotify;
    /// "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic" → Media Player; "308046B0AF4A39CB" (Firefox) → the id.
    /// </summary>
    public static string DisplayName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return "";
        var s = appId.Trim();
        var bang = s.LastIndexOf('!');
        if (bang >= 0 && bang < s.Length - 1)
            s = s[(bang + 1)..];
        s = Path.GetFileName(s.Replace('/', '\\').Split('\\')[^1]);
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        if (Known.TryGetValue(s, out var known))
            return known;
        // "Microsoft.ZuneMusic" style: the last dotted part
        var last = s.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? s;
        if (Known.TryGetValue(last, out known))
            return known;
        return last.Length > 0 ? char.ToUpperInvariant(last[0]) + last[1..] : s;
    }
}

public static class Timeline
{
    /// <summary>
    /// The position now. Players report it only now and then: while playing it
    /// moves on from the last report, at the playback rate, and stops at the end.
    /// </summary>
    public static TimeSpan Position(TimeSpan reported, DateTimeOffset reportedAt, DateTimeOffset now, bool playing, double rate, TimeSpan end)
    {
        var pos = reported;
        if (playing && reportedAt > DateTimeOffset.MinValue && now > reportedAt)
            pos += TimeSpan.FromTicks((long)((now - reportedAt).Ticks * (rate > 0 ? rate : 1)));
        if (pos < TimeSpan.Zero)
            pos = TimeSpan.Zero;
        if (end > TimeSpan.Zero && pos > end)
            pos = end;
        return pos;
    }

    /// <summary>"3:07", or "1:02:03" past an hour.</summary>
    public static string Clock(TimeSpan t)
    {
        if (t < TimeSpan.Zero)
            t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
