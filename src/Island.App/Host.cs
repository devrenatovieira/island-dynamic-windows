// SPDX-License-Identifier: GPL-3.0-or-later
// The contract between the island and everything that feeds it: services
// (media, battery, AI…) publish activities and toasts; tabs fill the open island.

using System.Windows;
using System.Windows.Threading;
using Island.Core;

namespace Island.App;

/// <summary>A live activity on the pill. The element factories are called each time it is shown.</summary>
public sealed class LiveActivity : IActivity
{
    public required string Id { get; init; }
    public int Priority { get; init; }
    /// <summary>Hex colour for the halo and the tint, e.g. "#1db954".</summary>
    public string? Accent { get; init; }
    public bool Glow { get; init; }
    /// <summary>Text between the left and right elements; null leaves only the two ends.</summary>
    public string? Center { get; init; }
    public Func<FrameworkElement>? Left { get; init; }
    public Func<FrameworkElement>? Right { get; init; }
    /// <summary>What the satellite bubble shows when this activity is second.</summary>
    public Func<FrameworkElement>? Bubble { get; init; }
    /// <summary>Tab opened by a click; ignored when <see cref="OnClick"/> is set.</summary>
    public string? Tab { get; init; }
    public Action? OnClick { get; init; }
}

public interface IIslandHost
{
    SettingsStore Store { get; }
    IslandSettings Settings { get; }
    Dispatcher Dispatcher { get; }
    bool Expanded { get; }

    void SetActivity(LiveActivity activity);
    void RemoveActivity(string id);
    bool HasActivity(string id);
    LiveActivity? GetActivity(string id);

    /// <summary>Show a toast; safe from any thread.</summary>
    void Toast(Toast toast);
    void WithdrawToast(string id);

    void Expand(string? tab = null);
    void Collapse();
    /// <summary>Re-measure the current view (its content changed size).</summary>
    void Relayout();

    T? Service<T>() where T : class, IIslandService;
}

/// <summary>A source of activities and toasts. Started once, disposed on quit.</summary>
public interface IIslandService : IDisposable
{
    void Start(IIslandHost host);
}

/// <summary>A page of the open island.</summary>
public abstract class IslandTab
{
    FrameworkElement? _content;

    public abstract string Id { get; }
    /// <summary>Segoe Fluent Icons glyph for the tab strip.</summary>
    public abstract string Glyph { get; }
    public abstract string Title { get; }
    /// <summary>False hides the tab (its feature is switched off).</summary>
    public virtual bool Available(IslandSettings s) => true;

    public FrameworkElement Content => _content ??= Build();

    protected abstract FrameworkElement Build();

    /// <summary>The tab came on screen: start live updates.</summary>
    public virtual void Shown() { }

    /// <summary>The tab left the screen: stop timers.</summary>
    public virtual void Hidden() { }
}
