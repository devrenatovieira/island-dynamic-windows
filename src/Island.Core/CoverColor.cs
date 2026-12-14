// SPDX-License-Identifier: GPL-3.0-or-later
// The accent of an album cover, for the island's halo and tint. Same idea as
// the Linux version: average the colourful pixels, ignore near-black,
// near-white and grey ones, then lift it so it reads on the black pill.

namespace Island.Core;

public static class CoverColor
{
    /// <summary>Pick an accent from BGRA32 pixels; null when the cover has no colour (all grey).</summary>
    public static string? Pick(ReadOnlySpan<byte> bgra)
    {
        double r = 0, g = 0, b = 0, weight = 0;
        for (var i = 0; i + 3 < bgra.Length; i += 4)
        {
            if (bgra[i + 3] < 128)
                continue; // transparent
            double pb = bgra[i], pg = bgra[i + 1], pr = bgra[i + 2];
            var max = Math.Max(pr, Math.Max(pg, pb));
            var min = Math.Min(pr, Math.Min(pg, pb));
            if (max < 40 || min > 225)
                continue; // near black or near white
            var sat = max == 0 ? 0 : (max - min) / max;
            if (sat < 0.2)
                continue; // grey
            // colourful pixels count more
            var w = sat * sat;
            r += pr * w;
            g += pg * w;
            b += pb * w;
            weight += w;
        }
        if (weight <= 0)
            return null;
        return Lift(r / weight, g / weight, b / weight);
    }

    /// <summary>Scale up so the brightest channel is at least 200: dark accents vanish on black.</summary>
    static string Lift(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        if (max > 0 && max < 200)
        {
            var k = 200 / max;
            r *= k;
            g *= k;
            b *= k;
        }
        static int C(double v) => (int)Math.Clamp(Math.Round(v), 0, 255);
        return $"#{C(r):x2}{C(g):x2}{C(b):x2}";
    }
}
