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
        new TimerTab(),
        new ClipboardTab(),
    ];

    public static IReadOnlyList<IIslandService> Services() =>
    [
        new MediaService(),
        new AudioService(),
        new WirelessService(),
        new SystemService(),
        new TimerService(),
        new ClipboardService(),
    ];

    /// <summary>Pages of "Personalizar Ilha" that belong to a feature.</summary>
    public static void RegisterSettingsPages()
    {
        SettingsWindow.Pages.Add((L.T("Música"), w => MediaPage(w)));
        SettingsWindow.Pages.Add((L.T("Controles"), w => ControlsPage(w)));
        SettingsWindow.Pages.Add((L.T("Timers"), w => TimersPage(w)));
        SettingsWindow.Pages.Add((L.T("Área de transferência"), w => ClipboardPage(w)));
    }

    static IEnumerable<System.Windows.UIElement> TimersPage(SettingsWindow w)
    {
        yield return SettingsWindow.Header(L.T("Timers"));
        yield return SettingsWindow.Switch(L.T("Timers na ilha"), w.S.EnableTimers, v => w.Save(s => s.EnableTimers = v),
            L.T("Timers, Pomodoro e cronômetro na aba Timers; o que termina primeiro aparece na ilha"));
        yield return SettingsWindow.Switch(L.T("Foco liga o Não perturbe"), w.S.FocusModeDnd, v => w.Save(s => s.FocusModeDnd = v),
            L.T("Enquanto o Pomodoro Foco roda; depois volta como estava"));
        yield return SettingsWindow.Switch(L.T("Som ao terminar"), w.S.TimerSound, v => w.Save(s => s.TimerSound = v));
        yield return SettingsWindow.SliderRow(L.T("Foco (minutos)"), w.S.FocusMinutes, 5, 90, v => w.Save(s => s.FocusMinutes = (int)v));
        yield return SettingsWindow.SliderRow(L.T("Pausa (minutos)"), w.S.BreakMinutes, 1, 30, v => w.Save(s => s.BreakMinutes = (int)v));
    }

    static IEnumerable<System.Windows.UIElement> ClipboardPage(SettingsWindow w)
    {
        yield return SettingsWindow.Header(L.T("Área de transferência"));
        yield return SettingsWindow.Note(L.T("O histórico fica só na memória: some quando a ilha fecha. Senhas que o gerenciador de senhas marca como secretas nunca entram."));
        yield return SettingsWindow.Switch(L.T("Histórico da área de transferência"), w.S.EnableClipboard, v => w.Save(s => s.EnableClipboard = v));
        yield return SettingsWindow.Switch(L.T("Escolher um item já cola"), w.S.ClipboardPasteOnSelect, v => w.Save(s => s.ClipboardPasteOnSelect = v),
            L.T("Desligado: só copia, e você cola com Ctrl+V"));
        yield return SettingsWindow.Switch(L.T("Aviso ao copiar"), w.S.ClipboardCopyToast, v => w.Save(s => s.ClipboardCopyToast = v),
            L.T("A ilha mostra rapidamente o que foi copiado"));
        yield return SettingsWindow.Switch(L.T("Guardar imagens"), w.S.ClipboardImages, v => w.Save(s => s.ClipboardImages = v),
            L.F("Até {n} MB cada", ("n", ClipHistory.MaxImage / (1024 * 1024))));
        yield return SettingsWindow.Switch(L.T("Atalho Win+Alt+V"), w.S.ClipboardShortcut, v => w.Save(s => s.ClipboardShortcut = v),
            L.T("Abre a ilha direto no histórico"));
        yield return SettingsWindow.SliderRow(L.T("Itens guardados"), w.S.ClipboardMaxItems, 3, 25, v => w.Save(s => s.ClipboardMaxItems = (int)v));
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
