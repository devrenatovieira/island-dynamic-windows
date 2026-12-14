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
    ];

    public static IReadOnlyList<IIslandService> Services() =>
    [
        new MediaService(),
    ];

    /// <summary>Pages of "Personalizar Ilha" that belong to a feature.</summary>
    public static void RegisterSettingsPages()
    {
        SettingsWindow.Pages.Add((L.T("Música"), w => MediaPage(w)));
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
}

/// <summary>A tab that talks to the island (opens other tabs, reads services).</summary>
interface IHostedTab
{
    void Attach(IIslandHost host);
}
