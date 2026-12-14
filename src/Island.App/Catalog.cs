// SPDX-License-Identifier: GPL-3.0-or-later
// Every tab and service of the island, in one place.

using Island.App.Services;
using Island.App.Tabs;
using Island.Core;

namespace Island.App;

static class Catalog
{
    public static IReadOnlyList<IslandTab> Tabs() =>
    [
        new HomeTab(),
        new MediaTab(),
        new ControlsTab(),
        new NotificationsTab(),
    ];

    public static IReadOnlyList<IIslandService> Services() =>
    [
        new MediaService(),
        new AudioService(),
        new WirelessService(),
        new SystemService(),
        new NotificationsService(),
        new DownloadService(),
        new PrivacyService(),
        new MeetingService(),
    ];

    /// <summary>Pages of "Personalizar Ilha" that belong to a feature.</summary>
    public static void RegisterSettingsPages()
    {
        SettingsWindow.Pages.Add((L.T("Música"), w => MediaPage(w)));
        SettingsWindow.Pages.Add((L.T("Controles"), w => ControlsPage(w)));
        SettingsWindow.Pages.Add((L.T("Notificações"), w => NotificationsPage(w)));
        SettingsWindow.Pages.Add((L.T("Downloads"), w => DownloadsPage(w)));
        SettingsWindow.Pages.Add((L.T("Reuniões"), w => MeetingsPage(w)));
    }

    static IEnumerable<System.Windows.UIElement> NotificationsPage(SettingsWindow w)
    {
        yield return SettingsWindow.Header(L.T("Notificações"));
        yield return SettingsWindow.Note(L.T("As notificações de outros apps aparecem na ilha e ficam na aba Notificações. O Windows só libera essa lista para apps com acesso a notificações; sem ele, a aba explica o que falta."));
        yield return SettingsWindow.Switch(L.T("Notificações na ilha"), w.S.EnableNotifications, v => w.Save(s => s.EnableNotifications = v),
            L.T("Desligado: a ilha não lê as notificações e esconde a aba"));
        yield return SettingsWindow.Switch(L.T("Mostrar avisos na ilha"), w.S.NotificationBanners, v => w.Save(s => s.NotificationBanners = v),
            L.T("Desligado: só ficam no histórico"));
        yield return SettingsWindow.Switch(L.T("Não perturbe"), w.S.DoNotDisturb, v => w.Save(s => s.DoNotDisturb = v),
            L.T("Os avisos esperam; pedidos que precisam de você continuam aparecendo"));
        yield return SettingsWindow.SliderRow(L.T("Verificar a cada (s)"), w.S.NotificationPollSeconds, NotificationPolicy.MinPollSeconds, NotificationPolicy.MaxPollSeconds,
            v => w.Save(s => s.NotificationPollSeconds = (int)v), L.T("Só quando o Windows não avisa sozinho das mudanças"));

        yield return SettingsWindow.Header(L.T("Notificações por app"));
        yield return SettingsWindow.Note(L.T("Silenciar: fica só no histórico. Fixar: o aviso fica na ilha até você clicar."));
        if (w.S.NotificationSeenApps.Count == 0)
        {
            yield return SettingsWindow.Note(L.T("Nenhum app notificou ainda"));
            yield break;
        }
        foreach (var app in w.S.NotificationSeenApps.ToList())
        {
            yield return SettingsWindow.Choice(app, AppRules.For(w.S.NotificationRules, app), v => w.Save(s => AppRules.Set(s.NotificationRules, app, v)),
                (AppRule.Normal, L.T("Normal")), (AppRule.Mute, L.T("Silenciar")), (AppRule.Pin, L.T("Fixar")));
        }
    }

    static IEnumerable<System.Windows.UIElement> MediaPage(SettingsWindow w)
    {
        yield return SettingsWindow.Header(L.T("Música"));
        yield return SettingsWindow.Note(L.T("Funciona com qualquer player que aparece no controle de mídia do Windows: Spotify, navegador, VLC, Media Player…"));
        yield return SettingsWindow.Switch(L.T("Mostrar música na ilha"), w.S.EnableMedia, v => w.Save(s => s.EnableMedia = v));
        yield return SettingsWindow.Switch(L.T("Avisar quando a música muda"), w.S.TrackChangeToast, v => w.Save(s => s.TrackChangeToast = v));
        yield return SettingsWindow.Switch(L.T("Tingir a ilha com a cor da capa"), w.S.MediaTint, v => w.Save(s => s.MediaTint = v));
        yield return SettingsWindow.Switch(L.T("Brilho em volta da ilha"), w.S.MediaGlow, v => w.Save(s => s.MediaGlow = v));
    }

    static IEnumerable<System.Windows.UIElement> DownloadsPage(SettingsWindow w)
    {
        yield return SettingsWindow.Header(L.T("Downloads"));
        yield return SettingsWindow.Note(L.T("A ilha olha a pasta Downloads: enquanto o navegador grava o arquivo temporário (.crdownload, .part…), mostra quanto já chegou. O Windows não informa o tamanho total, então não há porcentagem."));
        yield return SettingsWindow.Switch(L.T("Mostrar downloads em andamento"), w.S.EnableDownloads, v => w.Save(s => s.EnableDownloads = v));
        yield return SettingsWindow.Switch(L.T("Avisar quando um download termina"), w.S.DownloadFinishedToast, v => w.Save(s => s.DownloadFinishedToast = v),
            L.T("Com os botões Abrir e Mostrar na pasta"));
    }

    static IEnumerable<System.Windows.UIElement> MeetingsPage(SettingsWindow w)
    {
        yield return SettingsWindow.Header(L.T("Reuniões"));
        yield return SettingsWindow.Note(L.T("A ilha mostra quando um app usa o microfone ou a câmera, com o nome do app: o mesmo registro que o Windows mostra em Configurações → Privacidade."));
        yield return SettingsWindow.Switch(L.T("Mostrar microfone e câmera em uso"), w.S.EnablePrivacy, v => w.Save(s => s.EnablePrivacy = v));
        yield return SettingsWindow.Switch(L.T("Tempo de chamada ao lado do indicador"), w.S.PrivacyCallTimer, v => w.Save(s => s.PrivacyCallTimer = v));
        yield return SettingsWindow.Header(L.T("Próxima reunião"));
        yield return SettingsWindow.Note(L.T("Lê a agenda do Windows (Calendário e Outlook sincronizados neste PC). Se o Windows não liberar a agenda para a ilha, só o microfone e a câmera funcionam."));
        yield return SettingsWindow.Switch(L.T("Mostrar a próxima reunião da agenda"), w.S.EnableMeetings, v => w.Save(s => s.EnableMeetings = v));
        yield return SettingsWindow.SliderRow(L.T("Minutos antes da reunião"), w.S.MeetingLeadMinutes, 1, 60, v => w.Save(s => s.MeetingLeadMinutes = (int)v));
        yield return SettingsWindow.Switch(L.T("Avisar 1 minuto antes"), w.S.MeetingToast, v => w.Save(s => s.MeetingToast = v),
            L.T("Com o botão Entrar quando o evento tem link de Meet, Teams ou Zoom"));
    }

    static IEnumerable<System.Windows.UIElement> ControlsPage(SettingsWindow w)
    {
        yield return SettingsWindow.Header(L.T("Controles"));
        yield return SettingsWindow.Switch(L.T("Botão Sair (encerrar sessão)"), w.S.ShowLogout, v => w.Save(s => s.ShowLogout = v),
            L.T("Suspender, Sair, Reiniciar e Desligar sempre pedem um segundo clique"));
        yield return SettingsWindow.Header(L.T("Ações rápidas"));
        yield return SettingsWindow.Note(L.T("Seus comandos viram botões na aba Controles. Rodam no cmd, escondidos; se falharem, a ilha avisa."));
        yield return QuickActionsEditor(w);
    }

    /// <summary>One row per action (name, command, remove) and a button to add one.</summary>
    static System.Windows.UIElement QuickActionsEditor(SettingsWindow w)
    {
        var panel = new System.Windows.Controls.StackPanel();
        void Rebuild()
        {
            panel.Children.Clear();
            var actions = w.S.QuickActions;
            for (var i = 0; i < actions.Count; i++)
            {
                var index = i;
                var row = new System.Windows.Controls.Grid { Margin = new System.Windows.Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new System.Windows.GridLength(160) });
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition());
                row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = System.Windows.GridLength.Auto });
                var name = Box(actions[i].Label, L.T("Nome"), v => w.Save(s => { if (index < s.QuickActions.Count) s.QuickActions[index].Label = v; }));
                var cmd = Box(actions[i].Command, L.T("Comando"), v => w.Save(s => { if (index < s.QuickActions.Count) s.QuickActions[index].Command = v; }));
                cmd.Margin = new System.Windows.Thickness(8, 0, 8, 0);
                System.Windows.Controls.Grid.SetColumn(cmd, 1);
                var remove = new System.Windows.Controls.Button { Content = L.T("Remover"), Padding = new System.Windows.Thickness(10, 3, 10, 3) };
                remove.Click += (_, _) =>
                {
                    w.Save(s => { if (index < s.QuickActions.Count) s.QuickActions.RemoveAt(index); });
                    Rebuild();
                };
                System.Windows.Controls.Grid.SetColumn(remove, 2);
                row.Children.Add(name);
                row.Children.Add(cmd);
                row.Children.Add(remove);
                panel.Children.Add(row);
            }
            var add = new System.Windows.Controls.Button
            {
                Content = L.T("Adicionar ação"),
                Padding = new System.Windows.Thickness(12, 4, 12, 4),
                Margin = new System.Windows.Thickness(0, 8, 0, 0),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            };
            add.Click += (_, _) =>
            {
                w.Save(s => s.QuickActions.Add(new QuickAction { Label = L.T("Nova ação"), Command = "" }));
                Rebuild();
            };
            panel.Children.Add(add);
        }
        Rebuild();
        return panel;
    }

    static System.Windows.Controls.TextBox Box(string value, string name, Action<string> changed)
    {
        var box = new System.Windows.Controls.TextBox { Text = value, Padding = new System.Windows.Thickness(6, 4, 6, 4) };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        box.LostKeyboardFocus += (_, _) =>
        {
            if (box.Text != value)
            {
                value = box.Text;
                changed(box.Text.Trim());
            }
        };
        return box;
    }
}

/// <summary>A tab that talks to the island (opens other tabs, reads services).</summary>
interface IHostedTab
{
    void Attach(IIslandHost host);
}
