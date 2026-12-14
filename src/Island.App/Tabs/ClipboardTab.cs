// SPDX-License-Identifier: GPL-3.0-or-later
// Área de transferência: the last copies, newest first. A click (or the
// number key, or Enter for the newest) puts the item back and pastes it into
// the app you were using. Copied files can also be opened from here.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Island.App.Services;
using Island.Core;

namespace Island.App.Tabs;

sealed class ClipboardTab : IslandTab, IHostedTab
{
    IIslandHost? _host;
    ClipboardService? _clip;
    bool _shown;
    StackPanel? _list;
    Button? _clear;
    Window? _window;

    public override string Id => ClipboardService.TabId;
    public override string Glyph => "";
    public override string Title => L.T("Área de transferência");
    public override bool Available(IslandSettings s) => s.EnableClipboard;

    public void Attach(IIslandHost host)
    {
        _host = host;
        _clip = host.Service<ClipboardService>();
        if (_clip is not null)
            _clip.Changed += () => { if (_shown) Rebuild(); };
    }

    protected override FrameworkElement Build()
    {
        _clear = Ui.Pill(L.T("Limpar tudo"), () => _clip?.Clear(), glyph: "");
        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_clear, Dock.Right);
        head.Children.Add(_clear);
        head.Children.Add(Ui.Text(L.T("Copiados recentemente"), 12, FontWeights.SemiBold, Ui.FgDim));
        _list = Ui.Column(6);
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.Loaded += (_, _) =>
        {
            // number keys reach the window, not the page: listen there while shown
            if (_window is null && Window.GetWindow(root) is { } w)
            {
                _window = w;
                w.PreviewKeyDown += OnKey;
            }
        };
        return root;
    }

    void Rebuild()
    {
        if (_list is null || _clear is null || _clip is null)
            return;
        _list.Children.Clear();
        var items = _clip.Items;
        _clear.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0)
        {
            var empty = Ui.Column(6,
                Ui.Icon("", 30, Ui.FgFaint),
                Ui.Text(L.T("Nada copiado ainda"), 15, FontWeights.SemiBold),
                Ui.Text(L.T("Copie um texto, imagem ou arquivo e ele aparece aqui"), 12.5, fg: Ui.FgDim));
            foreach (var c in empty.Children.OfType<FrameworkElement>())
                c.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Margin = new Thickness(0, 50, 0, 0);
            _list.Children.Add(empty);
        }
        for (var i = 0; i < items.Count; i++)
            _list.Children.Add(Row(items[i], i + 1));
        _host?.Relayout();
    }

    FrameworkElement Row(ClipItem item, int n)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var num = Ui.Text(n <= 9 ? n.ToString(L.Culture) : "", 12, FontWeights.SemiBold, Ui.FgFaint);
        num.Width = 18;
        grid.Children.Add(num);

        FrameworkElement? lead = item.Kind switch
        {
            ClipKind.Image when item.Thumbnail is ImageSource img => new Border
            {
                Height = 56,
                MaxWidth = 160,
                CornerRadius = new CornerRadius(6),
                Child = new Image { Source = img, Stretch = Stretch.Uniform, Height = 56 },
            },
            ClipKind.Files => Ui.Icon(item.Files.Count > 1 ? "" : "", 16, Ui.FgDim),
            _ => null,
        };
        if (lead is not null)
        {
            lead.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(lead, 1);
            grid.Children.Add(lead);
        }

        var text = Ui.Text(ClipHistory.Describe(item), 13, trim: false);
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxHeight = 36; // two lines
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);

        var actions = Ui.Row(2);
        if (item.Kind == ClipKind.Files)
        {
            actions.Children.Add(Ui.IconButton("", item.Files.Count > 1 ? L.T("Abrir pasta") : L.T("Abrir"), () =>
            {
                if (_clip?.OpenFiles(item) != true)
                    _host?.Toast(new Toast { Glyph = "", Title = L.T("Não foi possível abrir"), Subtitle = ClipHistory.Describe(item), Accent = "#ff453a" });
            }, 13));
        }
        actions.Children.Add(Ui.IconButton("", L.T("Remover do histórico"), () => _clip?.Remove(item), 11));
        actions.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(actions, 3);
        grid.Children.Add(actions);

        var row = new Button
        {
            Content = grid,
            Style = Ui.Res<Style>("IslandButton"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 6, 6, 6),
        };
        System.Windows.Automation.AutomationProperties.SetName(row, ClipHistory.Describe(item));
        row.Click += (_, e) =>
        {
            // the open and remove buttons inside handle their own clicks
            if (e.OriginalSource == row)
                _clip?.Pick(item);
        };
        return row;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (!_shown || _clip is null || Keyboard.Modifiers != ModifierKeys.None)
            return;
        var index = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
            // Enter on a focused row clicks that row; elsewhere it pastes the newest
            Key.Enter when Keyboard.FocusedElement is not Button => 0,
            _ => -1,
        };
        if (index < 0 || index >= _clip.Items.Count)
            return;
        _clip.Pick(_clip.Items[index]);
        e.Handled = true;
    }

    public override void Shown()
    {
        _shown = true;
        Rebuild();
    }

    public override void Hidden() => _shown = false;
}
