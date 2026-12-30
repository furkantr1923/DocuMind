using System.Collections.Concurrent;
using DocuMind.Core.Common;
using SkiaSharp;

namespace DocuMind.Core.Documents;

/// <summary>
/// Finds a typeface for a font family. Missing fonts fall back to metric-compatible open fonts shipped with DocuMind,
/// so line breaks stay close to the original document.
/// </summary>
public static class Fonts
{
    private static readonly ConcurrentDictionary<(string, bool, bool), SKTypeface> Cache = new();
    private static readonly ConcurrentDictionary<int, SKTypeface?> Fallbacks = new();
    private static readonly Lazy<HashSet<string>> Installed = new(() =>
        new HashSet<string>(SKFontManager.Default.FontFamilies, StringComparer.OrdinalIgnoreCase));

    public static SKTypeface Get(string? family, bool bold, bool italic)
        => Cache.GetOrAdd((family ?? "", bold, italic), k => Load(k.Item1, k.Item2, k.Item3));

    /// <summary>A typeface that contains the character, or null when nothing on this computer does.</summary>
    public static SKTypeface? ForCharacter(int codepoint)
        => Fallbacks.GetOrAdd(codepoint, cp => SKFontManager.Default.MatchCharacter(cp));

    private static SKTypeface Load(string family, bool bold, bool italic)
    {
        var style = new SKFontStyle(bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        if (family.Length > 0 && Installed.Value.Contains(family) && SKFontManager.Default.MatchFamily(family, style) is { } exact)
            return exact;

        var suffix = (bold, italic) switch { (true, true) => "BoldItalic", (true, false) => "Bold", (false, true) => "Italic", _ => "Regular" };
        var file = Path.Combine(AppPaths.BundledAssets, "fonts", $"{Substitute(family)}-{suffix}.ttf");
        if (File.Exists(file) && SKTypeface.FromFile(file) is { } bundled) return bundled;
        return SKFontManager.Default.MatchFamily("Arial", style) ?? SKTypeface.Default;
    }

    /// <summary>Family name of the bundled replacement, for example "Carlito" for Calibri.</summary>
    public static string SubstituteName(string family) => Substitute(family) switch { "LiberationMono" => "Liberation Mono", "LiberationSerif" => "Liberation Serif", "Carlito" => "Carlito", _ => "Liberation Sans" };

    private static string Substitute(string family)
    {
        var f = family.ToLowerInvariant();
        if (f.Contains("courier") || f.Contains("consol") || f.Contains("mono")) return "LiberationMono";
        if (f.Contains("times") || f.Contains("cambria") || f.Contains("georgia") || f.Contains("garamond") || f.Contains("serif") && !f.Contains("sans"))
            return "LiberationSerif";
        if (f.Contains("calibri") || f.Contains("carlito")) return "Carlito";
        return "LiberationSans";
    }
}
