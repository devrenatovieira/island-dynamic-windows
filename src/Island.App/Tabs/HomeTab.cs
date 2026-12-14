// SPDX-License-Identifier: GPL-3.0-or-later
// Início: big clock, date, greeting, what is going on, and a quick note.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using Island.Core;

namespace Island.App.Tabs;

sealed class HomeTab : IslandTab, IHostedTab
{
    readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    IIslandHost? _host;
    TextBlock? _clock;
    TextBlock? _date;
    TextBlock? _greeting;
    StackPanel? _live;

    public override string Id => "home";
    public override string Glyph => "";
    public override string Title => L.T("Início");

    public void Attach(IIslandHost host) => _host = host;

    /// <summary>Extra rows other features add to Início (battery, system load…).</summary>
    public static readonly List<Func<IIslandHost, FrameworkElement?>> Sections = new();

    protected override FrameworkElement Build()
    {
        _clock = Ui.Text("", 46, FontWeights.SemiBold, trim: false);
        _clock.FontFamily = Ui.DisplayFont;
        Typography.SetNumeralAlignment(_clock, FontNumeralAlignment.Tabular);
        _date = Ui.Text("", 14, fg: Ui.FgDim);
        _greeting = Ui.Text("", 14, FontWeights.SemiBold);
        _live = Ui.Column(6);

        var left = Ui.Column(2, _greeting, _clock, _date);
        left.Width = 230;

        var note = new TextBox
        {
            Style = Ui.Res<Style>("IslandTextBox"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 120,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = _host?.Settings.Note ?? "",
        };
        System.Windows.Automation.AutomationProperties.SetName(note, L.T("Nota rápida"));
        var hint = Ui.Text(L.T("Escreva algo para lembrar…"), 12.5, fg: Ui.FgFaint);
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(12, 9, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Top;
        var noteBox = new Grid();
        noteBox.Children.Add(note);
        noteBox.Children.Add(hint);
        void SyncHint() => hint.Visibility = note.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SyncHint();
        // saved when you leave the box, not on every key
        note.TextChanged += (_, _) => SyncHint();
        note.LostKeyboardFocus += (_, _) =>
        {
            if (_host is not null && _host.Settings.Note != note.Text)
                _host.Store.Update(s => s.Note = note.Text);
        };

        var right = Ui.Column(8, Ui.Text(L.T("Nota rápida"), 12, FontWeights.SemiBold, Ui.FgDim), noteBox, _live);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(left);
        right.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        _clockTimer.Tick += (_, _) => Tick();
        return new ScrollViewer { Content = grid };
    }

    void Tick()
    {
        var now = DateTime.Now;
        var s = _host?.Settings;
        if (_clock is not null)
            _clock.Text = Format.Clock(now, s?.Clock24h ?? true);
        if (_date is not null)
            _date.Text = Format.LongDate(now);
        if (_greeting is not null)
            _greeting.Text = string.IsNullOrWhiteSpace(s?.UserName) ? L.T("Olá") : L.F("Olá, {name}", ("name", s.UserName));
    }

    public override void Shown()
    {
        Tick();
        RefreshSections();
        _clockTimer.Start();
    }

    public override void Hidden() => _clockTimer.Stop();

    void RefreshSections()
    {
        if (_live is null || _host is null)
            return;
        _live.Children.Clear();
        foreach (var section in Sections)
        {
            if (section(_host) is { } el)
                _live.Children.Add(el);
        }
        if (_live.Children.Count == 0)
            _live.Children.Add(Ui.Text(L.T("Nada acontecendo agora"), 12.5, fg: Ui.FgFaint));
    }
}
