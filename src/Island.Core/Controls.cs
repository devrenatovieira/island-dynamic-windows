// SPDX-License-Identifier: GPL-3.0-or-later
// Platform-free rules of the Controles tab.

namespace Island.Core;

/// <summary>
/// Power buttons (suspend, log out, restart, shut down) act on a second click
/// within a few seconds: one stray click must never end the session.
/// </summary>
public sealed class ConfirmGate(TimeSpan window)
{
    string? _armed;
    DateTimeOffset _until;

    /// <summary>The action waiting for its second click, if still in time.</summary>
    public string? Armed(DateTimeOffset now) => _armed is not null && now <= _until ? _armed : null;

    /// <summary>True when this press should run the action; false when it only armed it.</summary>
    public bool Press(string action, DateTimeOffset now)
    {
        if (Armed(now) == action)
        {
            _armed = null;
            return true;
        }
        _armed = action;
        _until = now + window;
        return false;
    }

    public void Reset() => _armed = null;
}

public enum PowerMode { Efficiency, Balanced, Performance }

public static class PowerModes
{
    // Windows power mode overlays (Settings → System → Power → Power mode)
    public static readonly Guid EfficiencyId = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid BalancedId = Guid.Empty;
    public static readonly Guid PerformanceId = new("ded574b5-45a0-4f42-8737-46345c09c238");

    public static Guid ToId(PowerMode m) => m switch
    {
        PowerMode.Efficiency => EfficiencyId,
        PowerMode.Performance => PerformanceId,
        _ => BalancedId,
    };

    /// <summary>Older ids (the Windows 10 "better battery"/"better performance" ones) read as the nearest mode.</summary>
    public static PowerMode FromId(Guid id)
    {
        if (id == EfficiencyId || id == new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f"))
            return PowerMode.Efficiency;
        if (id == PerformanceId)
            return PowerMode.Performance;
        return PowerMode.Balanced;
    }

    public static PowerMode Next(PowerMode m) => m switch
    {
        PowerMode.Efficiency => PowerMode.Balanced,
        PowerMode.Balanced => PowerMode.Performance,
        _ => PowerMode.Efficiency,
    };
}

public static class WifiRules
{
    /// <summary>WPA/WPA2/WPA3 personal: 8 to 63 characters (or 64 hex digits).</summary>
    public static bool ValidPassword(string? p)
    {
        if (string.IsNullOrEmpty(p))
            return false;
        if (p.Length == 64)
            return p.All(Uri.IsHexDigit);
        return p.Length is >= 8 and <= 63;
    }

    /// <summary>Signal bars 0–4 (as Windows reports them) to a Segoe Fluent Wi-Fi glyph.</summary>
    public static string Glyph(int bars) => bars switch
    {
        <= 0 => "",
        1 => "",
        2 => "",
        3 => "",
        _ => "",
    };
}
