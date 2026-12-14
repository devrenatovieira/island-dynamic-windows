// SPDX-License-Identifier: GPL-3.0-or-later
// Notificações: the history of other apps' notifications (newest first, up to
// 20 on screen), Do not disturb and Clear. When Windows does not give the
// island the list, the tab says why and what to do instead.

using System.Windows;
using System.Windows.Controls;
using Island.App.Services;
using Island.Core;

namespace Island.App.Tabs;

sealed class NotificationsTab : IslandTab, IHostedTab
{
    const int MaxShown = 20;

    IIslandHost? _host;
    NotificationsService? _svc;
    bool _shown;

    TextBlock? _count;
    StackPanel? _actions;
    StackPanel? _list;

    public override string Id => "notifications";
    public override string Glyph => "";
    public override string Title => L.T("Notificações");
    public override bool Available(IslandSettings s) => s.EnableNotifications;

    public void Attach(IIslandHost host)
    {
        _host = host;
        _svc = host.Service<NotificationsService>();
        if (_svc is not null)
            _svc.Changed += () => { if (_shown) Sync(); };
        host.Store.Changed += _ => host.Dispatcher.BeginInvoke(() => { if (_shown) Sync(); });
    }

    protected override FrameworkElement Build()
    {
        _count = Ui.Text("", 12.5, fg: Ui.FgDim);
        _actions = Ui.Row(6);
        var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_actions, Dock.Right);
        head.Children.Add(_actions);
        head.Children.Add(_count);

        _list = Ui.Column(6);
        var scroll = new ScrollViewer
        {
            Content = _list,
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(scroll);
        return root;
    }

    void Sync()
    {
        if (_list is null || _count is null || _actions is null || _host is null)
            return;
        _svc?.MarkRead();
        var items = _svc?.Items ?? [];
        var access = _svc?.Access ?? NotificationAccess.Unsupported;
        var dnd = _host.Settings.DoNotDisturb;

        _count.Text = items.Count > 0 ? L.N("{n} notificação", "{n} notificações", items.Count) : "";
        _actions.Children.Clear();
        _actions.Children.Add(Ui.Pill(L.T("Não perturbe"), () => _host.Store.Update(s => s.DoNotDisturb = !s.DoNotDisturb), primary: dnd, glyph: ""));
        if (items.Count > 0)
            _actions.Children.Add(Ui.Pill(L.T("Limpar"), () => _svc?.ClearAll(), glyph: ""));

        _list.Children.Clear();
        switch (access)
        {
            case NotificationAccess.Checking:
                _list.Children.Add(Empty("", L.T("Lendo notificações…"), ""));
                break;
            case NotificationAccess.Denied:
                _list.Children.Add(Empty("", L.T("Sem acesso às notificações"),
                    L.T("Libere a ilha em Configurações → Privacidade e segurança → Notificações (acesso a notificações)."),
                    () => SystemService.OpenSettings("privacy-notifications")));
                break;
            case NotificationAccess.Unsupported or NotificationAccess.Off:
                _list.Children.Add(Empty("", L.T("Notificações indisponíveis"),
                    L.T("O Windows só entrega as notificações de outros apps a apps instalados como pacote (MSIX) com acesso a notificações. Esta cópia da ilha roda sem pacote; os avisos da própria ilha continuam funcionando.")));
                break;
            default:
                if (items.Count == 0)
                    _list.Children.Add(Empty("", L.T("Tudo em dia"), L.T("Nenhuma notificação.")));
                var now = DateTimeOffset.Now;
                foreach (var item in items.Take(MaxShown))
                    _list.Children.Add(Row(item, now));
                break;
        }
        _host.Relayout();
    }

    FrameworkElement Row(NotificationItem item, DateTimeOffset now)
    {
        var meta = new DockPanel { LastChildFill = true };
        var time = Ui.Text(NotificationPolicy.Ago(item.Time, now), 11.5, fg: Ui.FgFaint);
        DockPanel.SetDock(time, Dock.Right);
        meta.Children.Add(time);
        meta.Children.Add(Ui.Text(item.App, 11.5, FontWeights.SemiBold, Ui.FgDim));

        var text = Ui.Column(2, meta, Ui.Text(item.Title, 13.5, FontWeights.SemiBold));
        if (item.Body.Length > 0)
        {
            var body = Ui.Text(item.Body, 12.5, fg: Ui.FgDim, trim: false);
            body.TextWrapping = TextWrapping.Wrap;
            body.TextTrimming = TextTrimming.CharacterEllipsis;
            body.MaxHeight = 36; // two lines
            text.Children.Add(body);
        }

        var close = Ui.IconButton("", L.T("Dispensar"), () => _svc?.Dismiss(item), 11);
        close.VerticalAlignment = VerticalAlignment.Top;
        var icon = Ui.Icon("", 18, Ui.FgDim);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 10, 0);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        Grid.SetColumn(close, 2);
        grid.Children.Add(close);
        return Ui.Card(grid, 10);
    }

    static FrameworkElement Empty(string glyph, string title, string text, Action? open = null)
    {
        var col = Ui.Column(6, Ui.Icon(glyph, 30, Ui.FgFaint), Ui.Text(title, 15, FontWeights.SemiBold));
        if (text.Length > 0)
        {
            var t = Ui.Text(text, 12.5, fg: Ui.FgDim, trim: false);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextAlignment = TextAlignment.Center;
            t.MaxWidth = 420;
            col.Children.Add(t);
        }
        if (open is not null)
            col.Children.Add(Ui.Pill(L.T("Abrir nas Configurações"), open, glyph: ""));
        foreach (var c in col.Children.OfType<FrameworkElement>())
            c.HorizontalAlignment = HorizontalAlignment.Center;
        col.Margin = new Thickness(0, 18, 0, 18);
        return col;
    }

    public override void Shown()
    {
        _shown = true;
        _svc?.Retry();
        Sync();
    }

    public override void Hidden() => _shown = false;
}
