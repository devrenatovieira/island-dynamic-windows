// SPDX-License-Identifier: GPL-3.0-or-later
// The rest of Controles: screen brightness, dark mode, power mode, the
// island's own Do not disturb, power actions and your quick actions.
//
// Power actions never run on the first click: ControlsTab passes them through
// a ConfirmGate. Nothing here blocks the UI thread: WMI and processes run on
// the thread pool.

using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Island.Core;
using Microsoft.Win32;
using PowerModes = Island.Core.PowerModes;

namespace Island.App.Services;

public sealed partial class SystemService : IIslandService
{
    const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    IIslandHost? _host;
    bool _disposed;

    /// <summary>Raised on the UI thread after any change.</summary>
    public event Action? Changed;

    /// <summary>0..1, or null when the screen has no software brightness (most desktop monitors).</summary>
    public double? Brightness { get; private set; }
    public bool DarkMode { get; private set; }
    public PowerMode? Power { get; private set; }

    public void Start(IIslandHost host)
    {
        _host = host;
        SystemEvents.UserPreferenceChanged += OnPreference;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        Refresh();
    }

    void OnPreference(object? s, UserPreferenceChangedEventArgs e) => Refresh();
    void OnPowerChanged(object? s, PowerModeChangedEventArgs e) => Refresh();

    /// <summary>Read everything again (cheap, off the UI thread). The tab calls it when shown.</summary>
    public void Refresh()
    {
        if (_disposed)
            return;
        _ = Task.Run(() =>
        {
            var brightness = ReadBrightness();
            var dark = ReadDarkMode();
            var power = ReadPowerMode();
            _host?.Dispatcher.BeginInvoke(() =>
            {
                Brightness = brightness;
                DarkMode = dark;
                Power = power;
                Changed?.Invoke();
            });
        });
    }

    // ------------------------------------------------------------ brightness ---

    static double? ReadBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (var o in searcher.Get())
            {
                using (o)
                    return Convert.ToDouble(o["CurrentBrightness"]) / 100.0;
            }
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException or InvalidCastException)
        {
            // no laptop panel (external monitors answer "not supported"): no slider
        }
        return null;
    }

    readonly object _brightnessLock = new();
    int _brightnessTarget = -1;
    bool _brightnessBusy;

    /// <summary>Set brightness; slider drags are coalesced so WMI is never flooded.</summary>
    public void SetBrightness(double level)
    {
        var target = (int)Math.Round(Math.Clamp(level, 0, 1) * 100);
        Brightness = target / 100.0;
        lock (_brightnessLock)
        {
            _brightnessTarget = target;
            if (_brightnessBusy)
                return; // the running worker picks the new target up
            _brightnessBusy = true;
        }
        _ = Task.Run(() =>
        {
            while (true)
            {
                int applied;
                lock (_brightnessLock)
                {
                    applied = _brightnessTarget;
                }
                try
                {
                    using var cls = new ManagementClass(@"root\WMI", "WmiMonitorBrightnessMethods", null);
                    foreach (var o in cls.GetInstances())
                    {
                        using (o)
                            ((ManagementObject)o).InvokeMethod("WmiSetBrightness", [1u, (byte)applied]);
                    }
                }
                catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException)
                {
                    Log.Error("brightness", e);
                }
                lock (_brightnessLock)
                {
                    if (_brightnessTarget == applied)
                    {
                        _brightnessBusy = false;
                        return;
                    }
                }
            }
        });
    }

    // ------------------------------------------------------------- dark mode ---

    static bool ReadDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public void SetDarkMode(bool dark)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey);
            key.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            key.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            // tell open apps and the taskbar to repaint in the new theme; a hung
            // window can make the broadcast wait, so never on the UI thread
            _ = Task.Run(() => SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", SMTO_ABORTIFHUNG, 200, out _));
            DarkMode = dark;
            Changed?.Invoke();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Error("dark mode", e);
        }
    }

    // ------------------------------------------------------------ power mode ---

    static PowerMode? ReadPowerMode()
    {
        try
        {
            return PowerGetEffectiveOverlayScheme(out var id) == 0 ? PowerModes.FromId(id) : null;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return null; // Windows without power modes
        }
    }

    public void CyclePowerMode()
    {
        if (Power is not { } current)
            return;
        var next = PowerModes.Next(current);
        try
        {
            if (PowerSetActiveOverlayScheme(PowerModes.ToId(next)) == 0)
                Power = next;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            Log.Error("power mode", e);
        }
        Changed?.Invoke();
    }

    // ------------------------------------------------------- Do not disturb ---

    /// <summary>The island's own: banners wait in the notification list; sticky ones (a request for you) still show.</summary>
    public bool DoNotDisturb => _host?.Settings.DoNotDisturb ?? false;

    public void ToggleDoNotDisturb()
    {
        _host?.Store.Update(s => s.DoNotDisturb = !s.DoNotDisturb);
        Changed?.Invoke();
    }

    // --------------------------------------------------------- power actions ---

    public static void Lock() => Guard("lock", () => LockWorkStation());

    public static void Suspend() => Guard("suspend", () => SetSuspendState(false, false, false));

    public static void LogOut() => Guard("log out", () => ExitWindowsEx(EWX_LOGOFF, SHTDN_REASON_FLAG_PLANNED));

    public static void Restart() => Run("shutdown.exe", "/r /t 0");

    public static void ShutDown() => Run("shutdown.exe", "/s /t 0");

    public static void Screenshot() => Open("ms-screenclip:");

    public static void OpenSettings(string page = "") => Open("ms-settings:" + page);

    static void Guard(string what, Func<bool> call)
    {
        try
        {
            if (!call())
                Log.Error($"{what} failed: win32 error {Marshal.GetLastPInvokeError()}");
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            Log.Error(what, e);
        }
    }

    public static void Open(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error($"open {uri}", e);
        }
    }

    static void Run(string file, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file, args) { CreateNoWindow = true, UseShellExecute = false })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error($"run {file}", e);
        }
    }

    // ---------------------------------------------------------- quick actions ---

    /// <summary>Run a quick action in cmd, hidden. A failure (exit code ≠ 0) comes back as a toast.</summary>
    public void RunQuickAction(QuickAction action)
    {
        _ = Task.Run(async () =>
        {
            string? failure = null;
            try
            {
                using var p = Process.Start(new ProcessStartInfo("cmd.exe")
                {
                    ArgumentList = { "/d", "/c", action.Command },
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                });
                if (p is null)
                {
                    failure = L.T("Não foi possível iniciar");
                }
                else
                {
                    var err = await p.StandardError.ReadToEndAsync();
                    await p.WaitForExitAsync();
                    if (p.ExitCode != 0)
                    {
                        var line = err.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                        failure = line ?? L.F("Saiu com código {code}", ("code", p.ExitCode));
                    }
                }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                failure = e.Message;
            }
            if (failure is not null)
            {
                _host?.Toast(new Toast
                {
                    Glyph = "",
                    Title = L.F("{action} falhou", ("action", action.Label)),
                    Subtitle = failure,
                    Accent = "#ff453a",
                });
            }
        });
    }

    public void Dispose()
    {
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnPreference;
        SystemEvents.PowerModeChanged -= OnPowerChanged;
    }

    // ------------------------------------------------------------------ win32 ---

    static readonly IntPtr HWND_BROADCAST = new(0xffff);
    const uint WM_SETTINGCHANGE = 0x001A;
    const uint SMTO_ABORTIFHUNG = 0x0002;
    const uint EWX_LOGOFF = 0x0;
    const uint SHTDN_REASON_FLAG_PLANNED = 0x80000000;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LockWorkStation();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ExitWindowsEx(uint flags, uint reason);

    [LibraryImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetSuspendState([MarshalAs(UnmanagedType.Bool)] bool hibernate, [MarshalAs(UnmanagedType.Bool)] bool force, [MarshalAs(UnmanagedType.Bool)] bool disableWake);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetEffectiveOverlayScheme(out Guid id);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSetActiveOverlayScheme(Guid id);
}
