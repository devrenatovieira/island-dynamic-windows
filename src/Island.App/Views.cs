// SPDX-License-Identifier: GPL-3.0-or-later
// The four faces of the island: at rest, a live activity, a toast and open.
// Each builds an element at its natural size; the window springs the pill
// around it.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Island.Core;

namespace Island.App;

static class Views
{
    public const double IdleHeight = 30;
    public const double LiveHeight = 36;

    /// <summary>At rest: the clock (or the clock and date, or nothing).</summary>
    public static FrameworkElement Idle(IslandSettings s, out Action refresh)
    {
        var text = Ui.Text("", 13, FontWeights.SemiBold, trim: false);
        text.FontFeatures(); // tabular digits: the pill does not wobble every minute
        var box = new Border { Height = IdleHeight, Padding = new Thickness(14, 0, 14, 0), Child = text };
        refresh = () =>
        {
            var now = DateTime.Now;
            text.Text = s.IdleContent switch
            {
                IdleContent.ClockDate => $"{Format.ShortDate(now)}  {Format.Clock(now, s.Clock24h)}",
                IdleContent.Empty => "",
                _ => Format.Clock(now, s.Clock24h),
            };
            box.Width = s.IdleContent == IdleContent.Empty ? 96 : double.NaN;
        };
        refresh();
        return box;
    }

    /// <summary>A live activity: [left] center text [right].</summary>
    public static FrameworkElement Live(LiveActivity a)
    {
        var grid = new Grid { Height = LiveHeight, MinWidth = 120 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (a.Left?.Invoke() is { } left)
        {
            left.Margin = new Thickness(10, 0, 0, 0);
            left.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(left);
        }
        if (!string.IsNullOrEmpty(a.Center))
        {
            var t = Ui.Text(a.Center, 13, FontWeights.SemiBold);
            t.MaxWidth = 230;
            t.Margin = new Thickness(10, 0, 10, 0);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(t, 1);
            grid.Children.Add(t);
        }
        else
        {
            grid.MinWidth = 150; // two ends apart, like the iPhone's music pill
        }
        if (a.Right?.Invoke() is { } right)
        {
            right.Margin = new Thickness(0, 0, 12, 0);
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 2);
            grid.Children.Add(right);
        }
        return grid;
    }

    /// <summary>A toast: an OSD bar or a banner with actions.</summary>
    public static FrameworkElement Toast(Toast t, Action dismiss)
    {
        var accent = Ui.Brush(t.Accent, Colors.White);
        FrameworkElement lead = Ui.Image(t.Image, t.Kind == ToastKind.Osd ? 22 : 38, 10)
            ?? (FrameworkElement)Ui.Icon(t.Glyph, t.Kind == ToastKind.Osd ? 16 : 20, accent);
        lead.VerticalAlignment = VerticalAlignment.Center;

        if (t.Kind == ToastKind.Osd)
        {
            var row = new Grid { Width = 250, Height = 40, Margin = new Thickness(14, 0, 14, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(lead);
            var level = Math.Clamp(t.Level ?? 0, 0, 1);
            var track = new Grid { Height = 6, Margin = new Thickness(8, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Ui.Surface });
            var fill = new Border { CornerRadius = new CornerRadius(3), Background = t.Accent is null ? Ui.Fg : accent, HorizontalAlignment = HorizontalAlignment.Left };
            track.SizeChanged += (_, e) => fill.Width = e.NewSize.Width * level;
            track.Children.Add(fill);
            Grid.SetColumn(track, 1);
            row.Children.Add(track);
            var pct = Ui.Text(t.Level is null ? t.Title : $"{Math.Round(level * 100)}", 12, FontWeights.SemiBold, Ui.FgDim);
            pct.MinWidth = 22;
            pct.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(pct, 2);
            row.Children.Add(pct);
            return row;
        }

        var body = new Grid { MinWidth = 260, MaxWidth = 400, Margin = new Thickness(12, 10, 12, 10) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lead.Margin = new Thickness(0, 0, 12, 0);
        body.Children.Add(lead);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Ui.Text(t.Title, 14, FontWeights.SemiBold));
        if (!string.IsNullOrEmpty(t.Subtitle))
        {
            var sub = Ui.Text(t.Subtitle, 12.5, fg: Ui.FgDim, trim: false);
            sub.TextWrapping = TextWrapping.Wrap;
            sub.MaxHeight = 54; // three lines, then cut
            texts.Children.Add(sub);
        }
        if (t.Actions.Count > 0)
        {
            var actions = Ui.Row(6);
            actions.Margin = new Thickness(0, 8, 0, 0);
            foreach (var act in t.Actions)
            {
                var run = act.Run;
                actions.Children.Add(Ui.Pill(act.Label, () => { dismiss(); run(); }, act.Primary));
            }
            texts.Children.Add(actions);
        }
        Grid.SetColumn(texts, 1);
        body.Children.Add(texts);

        var close = Ui.IconButton("", L.T("Fechar"), () => { dismiss(); t.OnClose?.Invoke(); }, 11);
        close.Width = close.Height = 26;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(6, -4, -4, 0);
        Grid.SetColumn(close, 2);
        body.Children.Add(close);
        return body;
    }

    /// <summary>Tabular figures, so digits keep their width as they change.</summary>
    static void FontFeatures(this TextBlock t) => Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
}

/// <summary>The open island: a strip of tabs over the selected page.</summary>
sealed class ExpandedView
{
    public const double Width = 600;
    public const double PageHeight = 330;

    readonly IReadOnlyList<IslandTab> _tabs;
    readonly StackPanel _strip = Ui.Row(2);
    readonly ContentControl _page = new() { Width = Width - 32, Height = PageHeight };
    readonly TextBlock _title = Ui.Text("", 15, FontWeights.SemiBold);
    IslandTab? _current;

    public ExpandedView(IReadOnlyList<IslandTab> tabs, Action openSettings)
    {
        _tabs = tabs;
        var header = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(_title);
        var gear = Ui.IconButton("", L.T("Personalizar Ilha"), openSettings, 15);
        DockPanel.SetDock(gear, Dock.Right);
        DockPanel.SetDock(_strip, Dock.Right);
        header.Children.Add(gear);
        header.Children.Add(_strip);
        var root = new DockPanel { Width = Width - 32, Margin = new Thickness(16, 12, 16, 16) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(_page);
        Element = root;
    }

    public FrameworkElement Element { get; }

    public string? CurrentTab => _current?.Id;

    public void Rebuild(IslandSettings s)
    {
        _strip.Children.Clear();
        foreach (var tab in Visible(s))
        {
            var t = tab;
            var b = Ui.IconButton(t.Glyph, t.Title, () => Select(t.Id, s));
            b.Style = Ui.Res<Style>("TabButton");
            b.Tag = t == _current ? "selected" : null;
            _strip.Children.Add(b);
        }
    }

    IEnumerable<IslandTab> Visible(IslandSettings s) =>
        s.Tabs.Select(id => _tabs.FirstOrDefault(t => t.Id == id)).OfType<IslandTab>().Where(t => t.Available(s));

    public void Select(string? id, IslandSettings s)
    {
        var tab = Visible(s).FirstOrDefault(t => t.Id == id) ?? _current ?? Visible(s).FirstOrDefault();
        if (tab is null)
            return;
        if (tab != _current)
        {
            _current?.Hidden();
            _current = tab;
            _page.Content = tab.Content;
            _title.Text = tab.Title;
            tab.Shown();
        }
        Rebuild(s);
    }

    public void Hide()
    {
        _current?.Hidden();
    }

    public void ShowAgain()
    {
        _current?.Shown();
    }
}

/// <summary>Ticks on each minute boundary (the idle clock), not every second.</summary>
sealed class MinuteTicker
{
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background);

    public MinuteTicker(Action tick)
    {
        _timer.Tick += (_, _) =>
        {
            tick();
            Arm();
        };
        Arm();
    }

    void Arm()
    {
        var now = DateTime.Now;
        _timer.Interval = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond) + TimeSpan.FromMilliseconds(50);
        _timer.Start();
    }

    public void Stop() => _timer.Stop();
}
