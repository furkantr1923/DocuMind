using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;

namespace DocuMind.Core.Slides;

internal static class Ns
{
    public static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    public static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    public static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static double Num(this XElement? e, string attribute, double fallback = 0)
        => double.TryParse(e?.Attribute(attribute)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public static string? Text(this XElement? e, string attribute) => e?.Attribute(attribute)?.Value;
    public static bool Flag(this XElement? e, string attribute, bool fallback = false)
        => e?.Attribute(attribute)?.Value is { } v ? v is "1" or "true" : fallback;
}

/// <summary>Theme colours and fonts of one slide master, plus the colour arithmetic DrawingML asks for.</summary>
internal sealed class SlideTheme
{
    private readonly Dictionary<string, SKColor> _scheme = [];
    private readonly Dictionary<string, string> _map = [];
    public string MajorFont { get; }
    public string MinorFont { get; }
    public XElement? Background(int index) => _backgrounds.ElementAtOrDefault(index);
    private readonly List<XElement> _backgrounds;

    public SlideTheme(XElement? theme, XElement? colorMap)
    {
        var elements = theme?.Element(Ns.A + "themeElements");
        foreach (var c in elements?.Element(Ns.A + "clrScheme")?.Elements() ?? [])
            _scheme[c.Name.LocalName] = Base(c.Elements().FirstOrDefault()) ?? SKColors.Black;
        foreach (var a in colorMap?.Attributes() ?? []) _map[a.Name.LocalName] = a.Value;
        var fonts = elements?.Element(Ns.A + "fontScheme");
        MajorFont = fonts?.Element(Ns.A + "majorFont")?.Element(Ns.A + "latin").Text("typeface") is { Length: > 0 } ma ? ma : "Calibri";
        MinorFont = fonts?.Element(Ns.A + "minorFont")?.Element(Ns.A + "latin").Text("typeface") is { Length: > 0 } mi ? mi : "Calibri";
        _backgrounds = elements?.Element(Ns.A + "fmtScheme")?.Element(Ns.A + "bgFillStyleLst")?.Elements().ToList() ?? [];
    }

    public string Font(string? typeface) => typeface switch
    {
        null or "" => MinorFont,
        _ when typeface.StartsWith("+mj") => MajorFont,
        _ when typeface.StartsWith("+mn") => MinorFont,
        _ => typeface
    };

    public SKColor Scheme(string name, SKColor? placeholder = null)
    {
        if (name == "phClr") return placeholder ?? SKColors.Black;
        if (_map.TryGetValue(name, out var mapped)) name = mapped;
        name = name switch { "tx1" => "dk1", "bg1" => "lt1", "tx2" => "dk2", "bg2" => "lt2", _ => name };
        return _scheme.TryGetValue(name, out var c) ? c : name.StartsWith("lt") ? SKColors.White : SKColors.Black;
    }

    private static SKColor? Base(XElement? e) => e?.Name.LocalName switch
    {
        "srgbClr" => SKColor.TryParse("#" + e.Text("val"), out var c) ? c : null,
        "sysClr" => SKColor.TryParse("#" + e.Text("lastClr"), out var c) ? c : e.Text("val") == "window" ? SKColors.White : SKColors.Black,
        "prstClr" => e.Text("val") switch
        {
            "white" => SKColors.White, "black" => SKColors.Black, "red" => SKColors.Red, "blue" => SKColors.Blue, "green" => SKColors.Green,
            "yellow" => SKColors.Yellow, "gray" or "grey" => SKColors.Gray, "orange" => SKColors.Orange, _ => SKColors.Black
        },
        _ => null
    };

    /// <summary>Colour of the first colour element inside <paramref name="holder"/> (solidFill, lnRef, …).</summary>
    public SKColor? Color(XElement? holder, SKColor? placeholder = null)
    {
        var e = holder?.Elements().FirstOrDefault(x => x.Name.LocalName is "srgbClr" or "schemeClr" or "sysClr" or "prstClr");
        if (e is null) return null;
        var color = e.Name.LocalName == "schemeClr" ? Scheme(e.Text("val") ?? "tx1", placeholder) : Base(e) ?? SKColors.Black;
        foreach (var t in e.Elements())
        {
            var v = t.Num("val") / 100000;
            switch (t.Name.LocalName)
            {
                case "alpha": color = color.WithAlpha((byte)Math.Clamp(v * 255, 0, 255)); break;
                case "lumMod": color = Hsl(color, l => l * v); break;
                case "lumOff": color = Hsl(color, l => l + v); break;
                case "shade": color = Mix(color, SKColors.Black, 1 - v); break;
                case "tint": color = Mix(color, SKColors.White, 1 - v); break;
            }
        }
        return color;
    }

    private static SKColor Hsl(SKColor c, Func<double, double> f)
    {
        c.ToHsl(out var h, out var s, out var l);
        return SKColor.FromHsl(h, s, (float)Math.Clamp(f(l / 100) * 100, 0, 100), c.Alpha);
    }

    public static SKColor Mix(SKColor a, SKColor b, double t)
    {
        byte M(byte x, byte y) => (byte)Math.Clamp(x + (y - x) * t, 0, 255);
        return new SKColor(M(a.Red, b.Red), M(a.Green, b.Green), M(a.Blue, b.Blue), a.Alpha);
    }
}
