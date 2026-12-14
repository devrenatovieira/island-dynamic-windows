// SPDX-License-Identifier: GPL-3.0-or-later
// Every feature has a setting and a switch in "Personalizar Ilha". Stored as
// JSON in %APPDATA%\IlhaDinamica\settings.json, written atomically.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Island.Core;

public enum IdleContent { Clock, ClockDate, Empty }
public enum IslandTheme { Classic, Glass, Outline, Minimal }
public enum LanguageChoice { Auto, Portuguese, English }

public sealed class QuickAction
{
    public string Label { get; set; } = "";
    public string Command { get; set; } = "";
}

public sealed class IslandSettings
{
    // ---- general
    public string UserName { get; set; } = "";
    public LanguageChoice Language { get; set; } = LanguageChoice.Auto;
    public bool StartWithWindows { get; set; } = true;
    public int VerticalOffset { get; set; } = 6;
    /// <summary>Device name of the screen (\\.\DISPLAY2); empty = primary.</summary>
    public string Monitor { get; set; } = "";
    public bool HideInFullscreen { get; set; } = true;

    // ---- look
    public IdleContent IdleContent { get; set; } = IdleContent.Clock;
    public bool Clock24h { get; set; } = true;
    public IslandTheme Theme { get; set; } = IslandTheme.Classic;
    public MotionStyle Motion { get; set; } = MotionStyle.Normal;
    /// <summary>Honour Windows' "Animation effects" switch.</summary>
    public bool MotionFollowSystem { get; set; } = true;
    public bool HoverGrow { get; set; } = true;
    public bool MediaTint { get; set; } = true;
    public bool MediaGlow { get; set; } = true;
    /// <summary>Equalizer and AI sparkle frame rate: light (≤10 fps), smooth or still.</summary>
    public string LiveAnimations { get; set; } = "light";

    // ---- toasts and notifications
    public double ToastSeconds { get; set; } = 5.9;
    public bool EnableOsd { get; set; } = true;
    public bool EnableNotifications { get; set; } = true;
    public Dictionary<string, string> NotificationRules { get; set; } = new(); // app → normal|mute|pin
    /// <summary>Other apps' notifications pop up as banners on the island; off = history only.</summary>
    public bool NotificationBanners { get; set; } = true;
    /// <summary>How often Windows' notification list is read when it cannot push changes (2–60 s).</summary>
    public int NotificationPollSeconds { get; set; } = 3;
    /// <summary>Apps that ever notified, newest first: the per-app rules list.</summary>
    public List<string> NotificationSeenApps { get; set; } = new();

    // ---- activities
    public bool EnableMedia { get; set; } = true;
    public bool TrackChangeToast { get; set; } = false;
    public bool MediaRotate { get; set; } = true;
    public bool EnableBattery { get; set; } = true;
    public bool EnableBluetooth { get; set; } = true;
    public bool EnableNetwork { get; set; } = true;
    public bool EnablePrivacy { get; set; } = true;
    /// <summary>Call time next to the privacy dots while the microphone or the camera is in use.</summary>
    public bool PrivacyCallTimer { get; set; } = true;
    public bool EnableMeetings { get; set; } = true;
    /// <summary>Minutes before a calendar event the island starts showing it (1–60).</summary>
    public int MeetingLeadMinutes { get; set; } = 10;
    public bool MeetingToast { get; set; } = true;
    public bool EnableDownloads { get; set; } = true;
    public bool DownloadFinishedToast { get; set; } = true;
    public bool EnableClipboard { get; set; } = true;
    public bool EnableTimers { get; set; } = true;
    public bool FocusModeDnd { get; set; } = true;
    public bool EnableSentinel { get; set; } = true;
    public bool EnableMascot { get; set; } = true;
    public string Mascot { get; set; } = "grumete";
    public List<QuickAction> QuickActions { get; set; } = new();
    /// <summary>The island's own Do not disturb: banners wait, sticky requests still show.</summary>
    public bool DoNotDisturb { get; set; } = false;
    /// <summary>"Sair" (sign out) next to Suspend, Restart and Shut down.</summary>
    public bool ShowLogout { get; set; } = true;
    public string Note { get; set; } = "";

    // ---- AI
    public bool EnableAi { get; set; } = true;
    public bool AiRotateAgents { get; set; } = true;
    public bool AiIdleIcon { get; set; } = true;
    public bool AiUsageAlerts { get; set; } = true;
    public bool AiUsageCountdown { get; set; } = true;
    public bool AiPrompts { get; set; } = true;

    // ---- tabs, in order
    public List<string> Tabs { get; set; } = ["home", "media", "controls", "ai", "notifications", "timers"];
}

public sealed class SettingsStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    readonly string _path;
    readonly object _lock = new();

    public SettingsStore(string path)
    {
        _path = path;
        Current = Read(path);
    }

    public IslandSettings Current { get; private set; }

    /// <summary>Raised after every change, on the thread that made it.</summary>
    public event Action<IslandSettings>? Changed;

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IlhaDinamica", "settings.json");

    public void Update(Action<IslandSettings> change)
    {
        lock (_lock)
        {
            change(Current);
            Save();
        }
        Changed?.Invoke(Current);
    }

    static IslandSettings Read(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<IslandSettings>(File.ReadAllText(path), Json) ?? new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // a damaged file must not stop the island: keep it aside and start fresh
            try { File.Copy(path, path + ".bad", overwrite: true); } catch (IOException) { }
        }
        return new();
    }

    void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Json));
        File.Move(tmp, _path, overwrite: true);
    }
}
