// SPDX-License-Identifier: GPL-3.0-or-later
// Timers: the big ring (main countdown) with −1/+1 min, play/pause, reset and
// "keep this one and start another", Pomodoro focus and break, presets, the
// other countdowns running beside it, and a stopwatch. No timer of its own: it
// redraws when the service ticks.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Island.App.Services;
using Island.Core;

namespace Island.App.Tabs;

sealed class TimerTab : IslandTab, IHostedTab
{
    static readonly int[] Presets = [1, 5, 10, 15, 30, 45, 60];

    IIslandHost? _host;
    TimerService? _timers;
    bool _shown;

    ProgressRing? _ring;
    TextBlock? _time;
    TextBlock? _label;
    Button? _play;
    Button? _keep;
    StackPanel? _modes;
    StackPanel? _extras;
    readonly List<(IslandTimer Timer, TextBlock Time)> _extraLabels = new();
    TextBlock? _swTime;
    Button? _swPlay;

    public override string Id => TimerService.TabId;
    public override string Glyph => "";
    public override string Title => L.T("Timers");
    public override bool Available(IslandSettings s) => s.EnableTimers;

    public void Attach(IIslandHost host)
    {
        _host = host;
        _timers = host.Service<TimerService>();
        if (_timers is not null)
        {
            _timers.Changed += () => { if (_shown) Sync(structure: true); };
            _timers.Ticked += () => { if (_shown) Sync(); };
        }
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(() => { if (_shown) BuildModes(); });
    }

    protected override FrameworkElement Build()
    {
        var orange = Ui.Brush(TimerService.Orange);
        _ring = new ProgressRing(132, 8, orange);
        _time = Ui.Text("", 28, FontWeights.SemiBold, trim: false);
        _time.FontFamily = Ui.DisplayFont;
        _time.HorizontalAlignment = HorizontalAlignment.Center;
        Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
        _label = Ui.Text("", 12, fg: Ui.FgDim);
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        var center = Ui.Column(0, _time, _label);
        center.VerticalAlignment = VerticalAlignment.Center;
        _ring.Children.Add(center);

        _play = Ui.IconButton("", L.T("Iniciar/Pausar"), () => _timers?.ToggleMain(), 24);
        _keep = Ui.IconButton("", L.T("Novo timer (este continua na lista)"), () => _timers?.KeepAndNew(), 15);
        var controls = Ui.Row(8,
            Ui.IconButton("", L.T("Menos 1 minuto"), () => _timers?.AddMinutes(-1), 15),
            _play,
            Ui.IconButton("", L.T("Mais 1 minuto"), () => _timers?.AddMinutes(1), 15),
            Ui.IconButton("", L.T("Zerar"), () => _timers?.ResetMain(), 15),
            _keep);
        controls.HorizontalAlignment = HorizontalAlignment.Center;

        _modes = Ui.Row(6);
        _modes.HorizontalAlignment = HorizontalAlignment.Center;
        BuildModes();

        var presets = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var m in Presets)
        {
            var b = Ui.Pill(m >= 60 ? $"{m / 60} h" : L.F("{n} min", ("n", m)), () => _timers?.StartMain(m));
            b.Margin = new Thickness(3);
            presets.Children.Add(b);
        }

        var side = Ui.Column(10, controls, _modes, presets);
        side.VerticalAlignment = VerticalAlignment.Center;
        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition());
        main.Children.Add(_ring);
        side.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(side, 1);
        main.Children.Add(side);

        _extras = Ui.Column(4);

        _swTime = Clock();
        _swPlay = Ui.IconButton("", L.T("Iniciar/Pausar cronômetro"), () => _timers?.ToggleStopwatch(), 14);
        var stopwatch = TimerRow(L.T("Cronômetro"), _swTime, _swPlay,
            Ui.IconButton("", L.T("Zerar cronômetro"), () => _timers?.ResetStopwatch(), 14));

        return new ScrollViewer { Content = Ui.Column(12, main, _extras, stopwatch), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>Focus and break buttons with the lengths chosen in Personalizar Ilha.</summary>
    void BuildModes()
    {
        if (_modes is null || _host is null)
            return;
        var s = _host.Settings;
        var focus = Math.Max(1, s.FocusMinutes);
        var pause = Math.Max(1, s.BreakMinutes);
        _modes.Children.Clear();
        _modes.Children.Add(Ui.Pill(L.F("Foco {n}", ("n", focus)), () => _timers?.StartMain(focus, TimerBoard.FocusLabel, focus: true), glyph: ""));
        _modes.Children.Add(Ui.Pill(L.F("Pausa {n}", ("n", pause)), () => _timers?.StartMain(pause, TimerBoard.BreakLabel), glyph: ""));
    }

    static TextBlock Clock()
    {
        var t = Ui.Text("", 14, FontWeights.SemiBold, trim: false);
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    static Border TimerRow(string name, TextBlock time, params Button[] buttons)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Ui.Text(name, 13));
        time.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(time, 1);
        grid.Children.Add(time);
        var row = Ui.Row(2, buttons);
        Grid.SetColumn(row, 2);
        grid.Children.Add(row);
        return Ui.Card(grid, 8);
    }

    void RebuildExtras()
    {
        if (_extras is null || _timers is null)
            return;
        _extras.Children.Clear();
        _extraLabels.Clear();
        foreach (var t in _timers.Board.Extras)
        {
            var timer = t;
            var time = Clock();
            _extraLabels.Add((timer, time));
            _extras.Children.Add(TimerRow(timer.Label, time,
                Ui.IconButton(timer.Running ? "" : "", L.T("Iniciar/Pausar"), () => _timers.Toggle(timer), 14),
                Ui.IconButton("", L.T("Remover timer"), () => _timers.Remove(timer), 12)));
        }
        _extras.Visibility = _extraLabels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Sync(bool structure = false)
    {
        if (_timers is null || _ring is null)
            return;
        var b = _timers.Board;
        if (structure || _extraLabels.Count != b.Extras.Count)
        {
            RebuildExtras();
            _host?.Relayout();
        }
        foreach (var (t, l) in _extraLabels)
            l.Text = _timers.Shown(t);
        _swTime!.Text = _timers.Shown(b.Stopwatch);
        _swPlay!.Content = b.Stopwatch.Running ? "" : "";
        var main = b.Main;
        _keep!.IsEnabled = main.Active;
        _time!.Text = _timers.Shown(main);
        _label!.Text = main.Active ? (main.Running ? main.Label : L.T("Pausado")) : L.T("Pronto");
        _ring.SetProgress(main.Active ? main.Progress(b.Now) : 0);
        _play!.Content = main.Running ? "" : "";
    }

    public override void Shown()
    {
        _shown = true;
        BuildModes();
        Sync(structure: true);
    }

    public override void Hidden() => _shown = false;
}
