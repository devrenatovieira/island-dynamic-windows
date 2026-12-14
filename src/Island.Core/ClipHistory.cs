// SPDX-License-Identifier: GPL-3.0-or-later
// Pure logic of the clipboard history (port of the Linux lib/cliphistory.js):
// newest first, no duplicates, a few items, kept only in memory. Secrets that
// password managers flag are never stored.

using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Island.Core;

public enum ClipKind { Text, Image, Files }

/// <summary>One copy. <see cref="Key"/> tells duplicates apart.</summary>
public sealed class ClipItem
{
    ClipItem(ClipKind kind, string key)
    {
        Kind = kind;
        Key = key;
    }

    public ClipKind Kind { get; }
    public string Key { get; }
    public string Text { get; private init; } = "";
    /// <summary>The image as copied (PNG or BMP bytes), for putting it back on the clipboard.</summary>
    public byte[]? ImageBytes { get; private init; }
    public IReadOnlyList<string> Files { get; private init; } = [];
    /// <summary>A small decoded preview the app attaches (an ImageSource); never read here.</summary>
    public object? Thumbnail { get; set; }

    public static ClipItem FromText(string text) => new(ClipKind.Text, "t:" + text) { Text = text };

    public static ClipItem FromImage(byte[] bytes) =>
        new(ClipKind.Image, "i:" + Convert.ToHexString(SHA256.HashData(bytes))) { ImageBytes = bytes };

    public static ClipItem FromFiles(IReadOnlyList<string> files) =>
        new(ClipKind.Files, "f:" + string.Join("\n", files)) { Files = files };
}

public static partial class ClipHistory
{
    public const int DefaultMax = 7;
    /// <summary>Longer texts are not kept (characters).</summary>
    public const int MaxText = 1024 * 1024;
    /// <summary>Bigger images are not kept (bytes).</summary>
    public const int MaxImage = 8 * 1024 * 1024;

    /// <summary>Clipboard formats a password manager (or Windows itself) sets on a secret copy.</summary>
    public const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";
    public const string HistoryFormat = "CanIncludeInClipboardHistory";
    public const string ViewerIgnoreFormat = "Clipboard Viewer Ignore";

    /// <summary>
    /// True when the copy must never be stored: flagged as excluded from
    /// monitors, or "CanIncludeInClipboardHistory" set to 0.
    /// </summary>
    /// <param name="formats">Names of the formats on the clipboard.</param>
    /// <param name="canIncludeInHistory">The DWORD of CanIncludeInClipboardHistory, when present.</param>
    public static bool IsSecret(IEnumerable<string> formats, uint? canIncludeInHistory)
    {
        if (canIncludeInHistory == 0)
            return true;
        return formats.Any(f => f.Equals(ExcludeFormat, StringComparison.OrdinalIgnoreCase)
                             || f.Equals(ViewerIgnoreFormat, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Text worth keeping: not blank and not huge.</summary>
    public static bool Keep(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= MaxText;

    /// <summary>
    /// Newest first, at most <paramref name="max"/> items. An item already in the
    /// list (same key) moves to the top instead of being duplicated. Returns a new list.
    /// </summary>
    public static List<ClipItem> Push(IReadOnlyList<ClipItem> items, ClipItem item, int max = DefaultMax)
    {
        var list = new List<ClipItem>(Math.Max(1, max)) { item };
        list.AddRange(items.Where(i => i.Key != item.Key));
        if (list.Count > Math.Max(1, max))
            list.RemoveRange(Math.Max(1, max), list.Count - Math.Max(1, max));
        return list;
    }

    /// <summary>One line for the list: whitespace collapsed, cut at <paramref name="max"/> chars.</summary>
    public static string Preview(string? text, int max = 200)
    {
        var flat = Spaces().Replace(text ?? "", " ").Trim();
        return flat.Length > max ? flat[..max] + "…" : flat;
    }

    /// <summary>Short text for a toast or a list row.</summary>
    public static string Describe(ClipItem item) => item.Kind switch
    {
        ClipKind.Text => Preview(item.Text, 80),
        ClipKind.Image => L.T("Imagem"),
        _ => item.Files.Count == 1
            ? FileName(item.Files[0])
            : L.F(L.N("{n} arquivo: {names}", "{n} arquivos: {names}", item.Files.Count), ("names", string.Join(", ", item.Files.Select(FileName)))),
    };

    static string FileName(string path)
    {
        // Windows paths, split by hand so the tests on Linux agree
        var trimmed = path.TrimEnd('\\', '/');
        var name = trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];
        return name.Length > 0 ? name : path;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
