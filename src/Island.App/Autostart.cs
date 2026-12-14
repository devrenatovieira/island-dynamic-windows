// SPDX-License-Identifier: GPL-3.0-or-later
// "Iniciar com o Windows": a value in the user's Run key, no admin rights needed.

using Microsoft.Win32;

namespace Island.App;

static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "IlhaDinamica";

    public static void Sync(bool enabled)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            var exe = Environment.ProcessPath;
            if (enabled && exe is not null)
                key.SetValue(ValueName, $"\"{exe}\"");
            else if (key.GetValue(ValueName) is not null)
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Error("autostart", e);
        }
    }
}
