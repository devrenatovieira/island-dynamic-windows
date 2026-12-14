// SPDX-License-Identifier: GPL-3.0-or-later
// Translations. As in the Linux version, the source strings are Portuguese and
// English comes from a table (Strings.En.cs). A missing entry falls back to
// Portuguese, so nothing ever shows a key.

using System.Globalization;

namespace Island.Core;

public static partial class L
{
    static bool _english = Detect(LanguageChoice.Auto);

    public static bool English => _english;

    public static void Use(LanguageChoice choice) => _english = Detect(choice);

    static bool Detect(LanguageChoice choice) => choice switch
    {
        LanguageChoice.English => true,
        LanguageChoice.Portuguese => false,
        _ => !CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("pt", StringComparison.OrdinalIgnoreCase),
    };

    public static CultureInfo Culture => _english ? CultureInfo.GetCultureInfo("en-US") : CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Translate a Portuguese source string.</summary>
    public static string T(string pt) => _english && En.TryGetValue(pt, out var en) ? en : pt;

    /// <summary>Translate, then fill {name} placeholders: F("{n} agentes", ("n", 3)).</summary>
    public static string F(string pt, params (string Key, object? Value)[] args)
    {
        var s = T(pt);
        foreach (var (key, value) in args)
            s = s.Replace("{" + key + "}", Convert.ToString(value, Culture));
        return s;
    }

    /// <summary>Singular/plural: N("{n} agente", "{n} agentes", count).</summary>
    public static string N(string one, string many, long n) => F(n == 1 ? one : many, ("n", n));
}
