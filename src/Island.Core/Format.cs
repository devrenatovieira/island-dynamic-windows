// SPDX-License-Identifier: GPL-3.0-or-later

namespace Island.Core;

public static class Format
{
    /// <summary>"14:32" or "2:32 PM".</summary>
    public static string Clock(DateTime t, bool h24) =>
        h24 ? t.ToString("HH:mm", L.Culture) : t.ToString("h:mm tt", L.Culture);

    /// <summary>"seg., 14 de dez." / "Mon, Dec 14".</summary>
    public static string ShortDate(DateTime t) =>
        L.English ? t.ToString("ddd, MMM d", L.Culture) : t.ToString("ddd, d 'de' MMM", L.Culture);

    /// <summary>"segunda-feira, 14 de dezembro" / "Monday, December 14".</summary>
    public static string LongDate(DateTime t)
    {
        var s = L.English ? t.ToString("dddd, MMMM d", L.Culture) : t.ToString("dddd, d 'de' MMMM", L.Culture);
        return s.Length > 0 ? char.ToUpper(s[0], L.Culture) + s[1..] : s;
    }

    /// <summary>Media position "3:07" or "1:02:45".</summary>
    public static string Duration(TimeSpan d)
    {
        if (d < TimeSpan.Zero)
            d = TimeSpan.Zero;
        return d.TotalHours >= 1 ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}" : $"{(int)d.TotalMinutes}:{d.Seconds:00}";
    }

    /// <summary>File size: "820 B", "12,3 MB" / "12.3 MB", "1,4 GB".</summary>
    public static string Bytes(long n)
    {
        if (n < 1024)
            return $"{Math.Max(0, n)} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        var v = n / 1024.0;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return (v >= 100 ? v.ToString("0", L.Culture) : v.ToString("0.0", L.Culture)) + " " + units[i];
    }

    /// <summary>Time left in words for a countdown badge: "3h15", "59m", "40s".</summary>
    public static string Countdown(TimeSpan d)
    {
        if (d <= TimeSpan.Zero)
            return "0s";
        if (d.TotalHours >= 1)
            return $"{(int)d.TotalHours}h{d.Minutes:00}";
        if (d.TotalMinutes >= 1)
            return $"{(int)d.TotalMinutes}m";
        return $"{(int)Math.Ceiling(d.TotalSeconds)}s";
    }
}
