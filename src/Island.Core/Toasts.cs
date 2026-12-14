// SPDX-License-Identifier: GPL-3.0-or-later
// Transient toasts: volume/brightness OSDs and banners (notifications, an
// agent that needs you…). One shows at a time; the rest wait in a queue.

namespace Island.Core;

public enum ToastKind { Osd, Banner }

public sealed class Toast
{
    public string? Id { get; init; }
    public ToastKind Kind { get; init; } = ToastKind.Banner;
    /// <summary>A Segoe Fluent Icons glyph, e.g. "" (volume).</summary>
    public string Glyph { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Subtitle { get; set; }
    /// <summary>0..1 for OSD bars; null hides the bar.</summary>
    public double? Level { get; set; }
    /// <summary>Hex colour such as "#ff9f0a".</summary>
    public string? Accent { get; set; }
    /// <summary>Path or URI of an image shown instead of the glyph (cover, app icon, photo).</summary>
    public string? Image { get; set; }
    public TimeSpan Duration { get; set; }
    /// <summary>Stays until acted on (a permission request, a call).</summary>
    public bool Sticky { get; init; }
    /// <summary>Tab to open when the toast is clicked.</summary>
    public string? Tab { get; init; }
    public Action? OnActivate { get; init; }
    /// <summary>Runs when the X closes the toast (not when an action does).</summary>
    public Action? OnClose { get; init; }
    public IReadOnlyList<ToastAction> Actions { get; init; } = [];

    public static TimeSpan DefaultDuration(ToastKind kind) =>
        kind == ToastKind.Osd ? TimeSpan.FromMilliseconds(1500) : TimeSpan.FromMilliseconds(4000);
}

public sealed record ToastAction(string Label, Action Run, bool Primary = false);

public enum ToastOutcome
{
    /// <summary>The toast is on screen now.</summary>
    Shown,
    /// <summary>The toast on screen had the same id and took the new content.</summary>
    Updated,
    /// <summary>Waiting behind another toast (or the open island).</summary>
    Queued,
    /// <summary>Dropped: an OSD while the island is open is stale by the time it closes.</summary>
    Dropped,
}

public sealed class ToastQueue
{
    readonly List<Toast> _queue = new();

    public Toast? Current { get; private set; }

    public IReadOnlyList<Toast> Waiting => _queue;

    /// <param name="expanded">The island is open: banners wait, OSDs are dropped.</param>
    public ToastOutcome Push(Toast t, bool expanded)
    {
        if (t.Duration == TimeSpan.Zero)
            t.Duration = Toast.DefaultDuration(t.Kind);
        if (expanded)
        {
            if (t.Kind == ToastKind.Osd)
                return ToastOutcome.Dropped;
            Enqueue(t);
            return ToastOutcome.Queued;
        }
        if (Current is not null && t.Id is not null && Current.Id == t.Id)
        {
            Current = t;
            return ToastOutcome.Updated;
        }
        if (Current is null)
        {
            Current = t;
            return ToastOutcome.Shown;
        }
        // a new OSD replaces an OSD on screen at once (volume keys held down)
        if (Current.Kind == ToastKind.Osd && t.Kind == ToastKind.Osd)
        {
            Current = t;
            return ToastOutcome.Shown;
        }
        Enqueue(t);
        return ToastOutcome.Queued;
    }

    void Enqueue(Toast t)
    {
        var same = t.Id is null ? -1 : _queue.FindIndex(q => q.Id == t.Id);
        if (same >= 0)
            _queue[same] = t;
        else if (t.Sticky)
            _queue.Insert(0, t); // something waiting for an answer jumps the line
        else
            _queue.Add(t);
    }

    /// <summary>The current toast ended; the next one (if any) takes its place.</summary>
    public Toast? Next()
    {
        Current = null;
        if (_queue.Count == 0)
            return null;
        Current = _queue[0];
        _queue.RemoveAt(0);
        return Current;
    }

    public bool Has(string id) => Current?.Id == id || _queue.Any(q => q.Id == id);

    /// <summary>Withdraw a toast by id; true when it was the one on screen.</summary>
    public bool Remove(string id)
    {
        _queue.RemoveAll(q => q.Id == id);
        if (Current?.Id != id)
            return false;
        Current = null;
        return true;
    }
}
