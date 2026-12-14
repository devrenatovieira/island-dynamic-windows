// SPDX-License-Identifier: GPL-3.0-or-later
// "Personalizar Ilha": every feature has a switch here. Pages are built from
// small row helpers; each change is saved at once and the island follows.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Island.Core;
using Screen = System.Windows.Forms.Screen;

namespace Island.App;

sealed class SettingsWindow : Window
{
    /// <summary>Pages other features add (title, builder).</summary>
    public static readonly List<(string Title, Func<SettingsWindow, IEnumerable<UIElement>> Build)> Pages = new();

    readonly SettingsStore _store;
    readonly ListBox _nav = new() { Width = 190, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    readonly ContentControl _page = new();

    public SettingsWindow(SettingsStore store)
    {
        _store = store;
        Title = L.T("Personalizar Ilha");
        Width = 820;
        Height = 620;
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Ui.Res<FontFamily>("TextFont");
        Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x22));
        Foreground = Brushes.White;
        Resources[typeof(TextBlock)] = new Style(typeof(TextBlock)); // plain text style inside this window

        var all = new List<(string, Func<SettingsWindow, IEnumerable<UIElement>>)>
        {
            (L.T("Geral"), w => w.General()),
            (L.T("Aparência"), w => w.Appearance()),
        };
        all.AddRange(Pages);

        foreach (var (title, build) in all)
        {
            var b = build;
            _nav.Items.Add(new ListBoxItem
            {
                Content = title,
                Foreground = Brushes.White,
                Padding = new Thickness(14, 9, 14, 9),
                Tag = b,
            });
        }
        _nav.SelectionChanged += (_, _) =>
        {
            if (_nav.SelectedItem is ListBoxItem { Tag: Func<SettingsWindow, IEnumerable<UIElement>> b })
                Show(b);
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var navBox = new Border { Background = new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x1A)), Padding = new Thickness(8, 16, 8, 16), Child = _nav };
        grid.Children.Add(navBox);
        var scroll = new ScrollViewer { Content = _page, Padding = new Thickness(28, 20, 28, 28) };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;
        _nav.SelectedIndex = 0;
    }

    public IslandSettings S => _store.Current;

    public void Save(Action<IslandSettings> change) => _store.Update(change);

    void Show(Func<SettingsWindow, IEnumerable<UIElement>> build)
    {
        var col = new StackPanel();
        foreach (var el in build(this))
            col.Children.Add(el);
        _page.Content = col;
    }

    // ------------------------------------------------------------- pages ---

    IEnumerable<UIElement> General()
    {
        yield return Header(L.T("Geral"));
        yield return TextRow(L.T("Seu nome"), S.UserName, v => Save(s => s.UserName = v.Trim()));
        yield return Choice(L.T("Idioma"), S.Language, v => Save(s => s.Language = v),
            (LanguageChoice.Auto, L.T("Automático")), (LanguageChoice.Portuguese, L.T("Português")), (LanguageChoice.English, L.T("Inglês")));
        yield return Switch(L.T("Iniciar com o Windows"), S.StartWithWindows, v => Save(s => s.StartWithWindows = v));
        var screens = Screen.AllScreens
            .Select((sc, i) => (sc.Primary ? "" : sc.DeviceName, $"{i + 1}: {sc.Bounds.Width}×{sc.Bounds.Height}{(sc.Primary ? " ★" : "")}"))
            .ToArray();
        if (screens.Length > 1)
            yield return Choice(L.T("Tela"), S.Monitor, v => Save(s => s.Monitor = v), screens);
        yield return SliderRow(L.T("Distância do topo (px)"), S.VerticalOffset, 0, 80, v => Save(s => s.VerticalOffset = (int)v));
        yield return Switch(L.T("Esconder em tela cheia"), S.HideInFullscreen, v => Save(s => s.HideInFullscreen = v));
    }

    IEnumerable<UIElement> Appearance()
    {
        yield return Header(L.T("Aparência"));
        yield return Choice(L.T("Em repouso"), S.IdleContent, v => Save(s => s.IdleContent = v),
            (IdleContent.Clock, L.T("Relógio")), (IdleContent.ClockDate, L.T("Relógio e data")), (IdleContent.Empty, L.T("Vazia")));
        yield return Switch(L.T("Relógio de 24 horas"), S.Clock24h, v => Save(s => s.Clock24h = v));
        yield return Choice(L.T("Tema"), S.Theme, v => Save(s => s.Theme = v),
            (IslandTheme.Classic, L.T("Clássico")), (IslandTheme.Glass, L.T("Vidro")),
            (IslandTheme.Outline, L.T("Contorno brilhante")), (IslandTheme.Minimal, L.T("Minimalista")));
        yield return Choice(L.T("Movimento"), S.Motion, v => Save(s => s.Motion = v),
            (MotionStyle.Smooth, L.T("Suave")), (MotionStyle.Normal, L.T("Normal")), (MotionStyle.Snappy, L.T("Rápido")));
        yield return Switch(L.T("Seguir \"Efeitos de animação\" do Windows"), S.MotionFollowSystem, v => Save(s => s.MotionFollowSystem = v));
        yield return Switch(L.T("Crescer ao passar o mouse"), S.HoverGrow, v => Save(s => s.HoverGrow = v));
    }

    // -------------------------------------------------------------- rows ---

    public static TextBlock Header(string text) => new()
    {
        Text = text,
        FontSize = 22,
        FontWeight = FontWeights.SemiBold,
        Foreground = Brushes.White,
        Margin = new Thickness(0, 0, 0, 14),
    };

    public static TextBlock Note(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF)),
        Margin = new Thickness(0, 2, 0, 12),
    };

    static Grid Row(string label, UIElement control, string? hint = null)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        if (hint is not null)
            texts.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), TextWrapping = TextWrapping.Wrap });
        g.Children.Add(texts);
        if (control is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            fe.Margin = new Thickness(16, 0, 0, 0);
        }
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        System.Windows.Automation.AutomationProperties.SetName(control, label);
        return g;
    }

    public static Grid Switch(string label, bool value, Action<bool> changed, string? hint = null)
    {
        var box = new CheckBox { IsChecked = value };
        box.Checked += (_, _) => changed(true);
        box.Unchecked += (_, _) => changed(false);
        return Row(label, box, hint);
    }

    public static Grid TextRow(string label, string value, Action<string> changed, string? hint = null)
    {
        var box = new TextBox { Text = value, Width = 240, Padding = new Thickness(6, 4, 6, 4) };
        box.LostKeyboardFocus += (_, _) => { if (box.Text != value) { value = box.Text; changed(box.Text); } };
        return Row(label, box, hint);
    }

    public static Grid SliderRow(string label, double value, double min, double max, Action<double> changed, string? hint = null)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, Width = 200, IsSnapToTickEnabled = true, TickFrequency = 1 };
        var shown = new TextBlock { Text = $"{value:0}", Width = 34, Foreground = Brushes.White, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => shown.Text = $"{e.NewValue:0}";
        // saved when released, not on every pixel of the drag
        slider.PreviewMouseUp += (_, _) => changed(slider.Value);
        slider.KeyUp += (_, _) => changed(slider.Value);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(slider);
        row.Children.Add(shown);
        return Row(label, row, hint);
    }

    public static Grid Choice<T>(string label, T value, Action<T> changed, params (T Value, string Label)[] options)
    {
        var combo = new ComboBox { Width = 240 };
        foreach (var (v, l) in options)
            combo.Items.Add(new ComboBoxItem { Content = l, Tag = v });
        combo.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => EqualityComparer<T>.Default.Equals(o.Value, value)));
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: T v })
                changed(v);
        };
        return Row(label, combo);
    }
}
