// SPDX-License-Identifier: GPL-3.0-or-later

using System.Windows;
using System.Windows.Threading;
using Island.Core;

namespace Island.App;

public partial class App : Application
{
    const string InstanceName = "Local\\IlhaDinamica";
    const string WakeEventName = "Local\\IlhaDinamica.Open";

    Mutex? _single;
    EventWaitHandle? _wake;
    RegisteredWaitHandle? _wakeWait;
    Tray? _tray;
    IslandWindow? _island;
    SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("unhandled", ev.ExceptionObject as Exception);

        // one island per session: a second launch just opens the first one
        _single = new Mutex(true, InstanceName, out var first);
        if (!first)
        {
            try
            {
                using var wake = EventWaitHandle.OpenExisting(WakeEventName);
                wake.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                MessageBox.Show(L.T("A Ilha Dinâmica já está aberta"), L.T("Ilha Dinâmica"));
            }
            Shutdown();
            return;
        }

        var store = new SettingsStore(SettingsStore.DefaultPath);
        L.Use(store.Current.Language);
        Autostart.Sync(store.Current.StartWithWindows);
        store.Changed += s => Autostart.Sync(s.StartWithWindows);

        Catalog.RegisterSettingsPages();
        var tabs = Catalog.Tabs();
        var services = Catalog.Services();
        var island = new IslandWindow(store, tabs, services, () => OpenSettings(store));
        _island = island;
        foreach (var tab in tabs.OfType<IHostedTab>())
            tab.Attach(island);
        island.Show();

        _tray = new Tray(store, () => island.Expand(), () => OpenSettings(store), Quit);

        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        _wakeWait = ThreadPool.RegisterWaitForSingleObject(_wake, (_, _) => island.Expand(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    void OpenSettings(SettingsStore store)
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(store);
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    void Quit()
    {
        _island?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _wakeWait?.Unregister(null);
        _wake?.Dispose();
        _tray?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }

    static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // one broken service must not take the whole island down
        Log.Error("ui thread", e.Exception);
        e.Handled = true;
    }
}
