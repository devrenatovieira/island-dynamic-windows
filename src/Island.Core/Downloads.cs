// SPDX-License-Identifier: GPL-3.0-or-later
// Platform-free pieces of the downloads feature. Browsers write a temporary
// file in the Downloads folder (Chrome/Edge "*.crdownload", Firefox "*.part",
// others "*.partial", "*.download", "*.tmp"…) and rename it when it is done.
// The file system says nothing about the total size, so progress is shown by
// growth: bytes so far and speed, with no percentage (indeterminate).

namespace Island.Core;

public static class DownloadNames
{
    static readonly string[] TempSuffixes = [".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp"];

    /// <summary>The file name of a Windows or Unix path (tests run on Linux, paths come from Windows).</summary>
    public static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    /// <summary>A browser's temporary download file ("x.zip.crdownload").</summary>
    public static bool IsPartial(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        foreach (var s in TempSuffixes)
        {
            if (name.Length > s.Length && name.EndsWith(s, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The name the download will have: "x.zip.crdownload" → "x.zip"; null while the
    /// browser has not picked it yet ("Unconfirmed 123.crdownload", "abc.tmp").
    /// </summary>
    public static string? FinalName(string? partial)
    {
        if (!IsPartial(partial))
            return null;
        var dot = partial!.LastIndexOf('.');
        var name = partial[..dot];
        if (name.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(name).Length == 0)
            return null;
        return name;
    }

    /// <summary>
    /// A rename from a temporary name to a final one means a download ended:
    /// the final name, or null (hidden and Office lock files are not downloads).
    /// </summary>
    public static string? Finished(string? oldName, string? newName)
    {
        if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || newName.StartsWith('.') || newName.StartsWith("~$", StringComparison.Ordinal))
            return null;
        return IsPartial(oldName) && !IsPartial(newName) ? newName : null;
    }
}

/// <summary>One download in progress, measured by how its temporary file grows.</summary>
public sealed class DownloadProgress
{
    // weight of the newest sample in the speed average: smooth but quick to follow
    const double SpeedWeight = 0.3;

    bool _measured;

    /// <param name="bytes">Size when first seen, or null when not read yet.</param>
    public DownloadProgress(string path, long? bytes, DateTimeOffset now)
    {
        Path = path;
        Bytes = Math.Max(0, bytes ?? 0);
        _measured = bytes is not null;
        StartedAt = now;
        GrewAt = now;
        SampledAt = now;
    }

    public string Path { get; private set; }
    public long Bytes { get; private set; }
    public DateTimeOffset StartedAt { get; }
    /// <summary>Last time the file got bigger.</summary>
    public DateTimeOffset GrewAt { get; private set; }
    DateTimeOffset SampledAt { get; set; }
    /// <summary>Smoothed bytes per second; 0 until two samples are known.</summary>
    public double BytesPerSecond { get; private set; }

    /// <summary>The readable name: the final one when known, else the temporary one.</summary>
    public string Name
    {
        get
        {
            var file = DownloadNames.FileName(Path);
            return DownloadNames.FinalName(file) ?? file;
        }
    }

    public void Rename(string path) => Path = path;

    /// <summary>A new size reading.</summary>
    public void Sample(long bytes, DateTimeOffset now)
    {
        if (!_measured)
        {
            // the first reading is the baseline: what arrived before we looked is not speed
            _measured = true;
            Bytes = Math.Max(0, bytes);
            SampledAt = GrewAt = now;
            return;
        }
        var dt = (now - SampledAt).TotalSeconds;
        if (dt <= 0)
            return;
        var grew = Math.Max(0, bytes - Bytes);
        var rate = grew / dt;
        BytesPerSecond = BytesPerSecond == 0 ? rate : BytesPerSecond + SpeedWeight * (rate - BytesPerSecond);
        if (bytes > Bytes)
            GrewAt = now;
        Bytes = Math.Max(0, bytes);
        SampledAt = now;
    }

    /// <summary>No growth for <paramref name="timeout"/>: paused or abandoned by the browser.</summary>
    public bool Stalled(DateTimeOffset now, TimeSpan timeout) => now - GrewAt >= timeout;
}

/// <summary>Every download in progress, keyed by its temporary file path.</summary>
public sealed class DownloadTracker
{
    readonly Dictionary<string, DownloadProgress> _items = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _items.Count;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<DownloadProgress> Active => _items.Values.OrderByDescending(d => d.StartedAt).ToList();

    public IEnumerable<string> Paths => _items.Keys;

    /// <summary>
    /// A temporary file appeared or changed, with its size when known (null: the
    /// size is read later). True when it is a new download.
    /// </summary>
    public bool Seen(string path, long? bytes, DateTimeOffset now)
    {
        if (!DownloadNames.IsPartial(DownloadNames.FileName(path)))
            return false;
        if (_items.TryGetValue(path, out var d))
        {
            if (bytes is { } n)
                d.Sample(n, now);
            return false;
        }
        _items[path] = new DownloadProgress(path, bytes, now);
        return true;
    }

    /// <summary>
    /// A rename in the folder. Temporary → temporary (Chrome's "Unconfirmed 1.crdownload" →
    /// "x.zip.crdownload") keeps tracking; temporary → final returns the finished file's name.
    /// </summary>
    public string? Renamed(string oldPath, string newPath)
    {
        var oldName = DownloadNames.FileName(oldPath);
        var newName = DownloadNames.FileName(newPath);
        if (_items.Remove(oldPath, out var d) && DownloadNames.IsPartial(newName))
        {
            d.Rename(newPath);
            _items[newPath] = d;
            return null;
        }
        return DownloadNames.Finished(oldName, newName);
    }

    /// <summary>The temporary file was deleted: cancelled, or finished by copy-and-delete.</summary>
    public bool Gone(string path) => _items.Remove(path);

    /// <summary>Drop downloads that stopped growing; returns how many went.</summary>
    public int Prune(DateTimeOffset now, TimeSpan timeout)
    {
        var stale = _items.Where(kv => kv.Value.Stalled(now, timeout)).Select(kv => kv.Key).ToList();
        foreach (var k in stale)
            _items.Remove(k);
        return stale.Count;
    }

    public void Clear() => _items.Clear();
}
