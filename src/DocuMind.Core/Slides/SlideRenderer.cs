using System.Globalization;
using System.Xml.Linq;
using DocuMind.Core.Documents;
using SkiaSharp;

namespace DocuMind.Core.Slides;

internal sealed class SlideContext
{
    public required XElement Slide { get; init; }
    public XElement? Layout { get; init; }
    public XElement? Master { get; init; }
    public XElement? Theme { get; init; }
    public XElement? Presentation { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public int Number { get; init; }
    /// <summary>Loads a picture by relationship id from the slide (0), layout (1) or master (2).</summary>
    public required Func<int, string, SKImage?> Image { get; init; }
}

/// <summary>
/// Draws a slide with placeholder and theme inheritance: shapes, pictures, groups, tables, gradients, bullets and
/// autofit. Charts and SmartArt are shown as labelled frames because they need their own engines.
/// </summary>
internal sealed class SlideRenderer(SKCanvas canvas, SlideContext ctx)
{
    private const double Emu = 12700;
    private readonly SlideTheme _theme = new(ctx.Theme, ctx.Master?.Element(Ns.P + "clrMap"));

    private static readonly XName Sp = Ns.P + "sp", Pic = Ns.P + "pic", Grp = Ns.P + "grpSp", Cxn = Ns.P + "cxnSp", Frame = Ns.P + "graphicFrame";

    public void Draw()
    {
        DrawBackground();
        var showMaster = ctx.Slide.Flag("showMasterSp", true);
        if (showMaster && (ctx.Layout?.Flag("showMasterSp", true) ?? true)) DrawTree(ctx.Master, 2, inherited: true);
        if (showMaster) DrawTree(ctx.Layout, 1, inherited: true);
        DrawTree(ctx.Slide, 0, inherited: false);
    }

    private void DrawBackground()
    {
        canvas.Clear(SKColors.White);
        var full = new SKRect(0, 0, (float)ctx.Width, (float)ctx.Height);
        foreach (var (root, level) in new[] { (ctx.Slide, 0), (ctx.Layout, 1), (ctx.Master, 2) })
        {
            var bg = root?.Element(Ns.P + "cSld")?.Element(Ns.P + "bg");
            if (bg is null) continue;
            if (bg.Element(Ns.P + "bgPr") is { } pr) FillPath(Rect(full), full, pr, level, null);
            else if (bg.Element(Ns.P + "bgRef") is { } r)
            {
                var color = _theme.Color(r);
                var style = _theme.Background((int)r.Num("idx") - 1001);
                if (style is not null && style.Name.LocalName != "blipFill") FillPath(Rect(full), full, new XElement("x", style), level, color);
                else if (color is { } c) canvas.Clear(c);
            }
            return;
        }
    }

    private static SKPath Rect(SKRect r)
    {
        using var b = new SKPathBuilder();
        b.AddRect(r);
        return b.Detach();
    }

    private void DrawTree(XElement? root, int level, bool inherited)
    {
        if (root?.Element(Ns.P + "cSld")?.Element(Ns.P + "spTree") is { } tree)
            foreach (var e in tree.Elements()) DrawElement(e, level, inherited);
    }

    private void DrawElement(XElement e, int level, bool inherited)
    {
        // Placeholders of masters and layouts only serve as templates.
        if (inherited && e.Descendants(Ns.P + "ph").Any()) return;
        if (e.Descendants(Ns.P + "cNvPr").FirstOrDefault().Flag("hidden")) return;
        if (e.Name == Sp || e.Name == Cxn) DrawShape(e, level);
        else if (e.Name == Pic) DrawPicture(e, level);
        else if (e.Name == Frame) DrawFrame(e, level);
        else if (e.Name == Grp) DrawGroup(e, level, inherited);
        else if (e.Name.LocalName == "AlternateContent")
            foreach (var c in (e.Elements().FirstOrDefault(x => x.Name.LocalName == "Fallback") ?? e.Elements().First()).Elements()) DrawElement(c, level, inherited);
    }

    // ---- geometry -------------------------------------------------------------------------------------------------

    private readonly record struct Box(SKRect Rect, float Rotation, bool FlipH, bool FlipV);

    private static Box? BoxOf(XElement? xfrm)
    {
        var off = xfrm?.Element(Ns.A + "off");
        var ext = xfrm?.Element(Ns.A + "ext");
        if (off is null || ext is null) return null;
        var r = SKRect.Create((float)(off.Num("x") / Emu), (float)(off.Num("y") / Emu), (float)(ext.Num("cx") / Emu), (float)(ext.Num("cy") / Emu));
        return new Box(r, (float)(xfrm.Num("rot") / 60000), xfrm.Flag("flipH"), xfrm.Flag("flipV"));
    }

    private void Transform(Box b, bool flip)
    {
        if (b.Rotation != 0) canvas.RotateDegrees(b.Rotation, b.Rect.MidX, b.Rect.MidY);
        if (flip && (b.FlipH || b.FlipV)) canvas.Scale(b.FlipH ? -1 : 1, b.FlipV ? -1 : 1, b.Rect.MidX, b.Rect.MidY);
    }

    private void DrawGroup(XElement g, int level, bool inherited)
    {
        var x = g.Element(Ns.P + "grpSpPr")?.Element(Ns.A + "xfrm");
        canvas.Save();
        if (BoxOf(x) is { } b)
        {
            Transform(b, true);
            XElement? co = x!.Element(Ns.A + "chOff"), ce = x.Element(Ns.A + "chExt");
            double cw = ce.Num("cx") / Emu, ch = ce.Num("cy") / Emu;
            canvas.Translate(b.Rect.Left, b.Rect.Top);
            if (cw > 0 && ch > 0) canvas.Scale((float)(b.Rect.Width / cw), (float)(b.Rect.Height / ch));
            canvas.Translate((float)(-co.Num("x") / Emu), (float)(-co.Num("y") / Emu));
        }
        foreach (var e in g.Elements()) DrawElement(e, level, inherited);
        canvas.Restore();
    }

    /// <summary>The shape itself followed by the layout and master placeholders it inherits from.</summary>
    private List<XElement> Chain(XElement shape, int level)
    {
        var chain = new List<XElement> { shape };
        var ph = shape.Descendants(Ns.P + "ph").FirstOrDefault();
        if (ph is null) return chain;
        var type = ph.Text("type") ?? "obj";
        var idx = ph.Text("idx");
        if (level == 0 && Find(ctx.Layout, h => idx is not null && h.Text("idx") == idx || idx is null && Same(h.Text("type") ?? "obj", type)) is { } l)
        {
            chain.Add(l);
            type = l.Descendants(Ns.P + "ph").First().Text("type") ?? type;
        }
        var masterType = type switch { "ctrTitle" or "title" => "title", "dt" or "ftr" or "sldNum" => type, _ => "body" };
        if (level < 2 && Find(ctx.Master, h => h.Text("type") == masterType) is { } m) chain.Add(m);
        return chain;

        static XElement? Find(XElement? root, Func<XElement, bool> match)
            => root?.Descendants(Ns.P + "ph").FirstOrDefault(match)?.Ancestors().FirstOrDefault(a => a.Name == Sp || a.Name == Pic);
        static bool Same(string a, string b) => a == b || (a is "title" or "ctrTitle") && (b is "title" or "ctrTitle");
    }

    private static string StyleKind(List<XElement> chain)
    {
        var types = chain.SelectMany(c => c.Descendants(Ns.P + "ph").Take(1)).Select(p => p.Text("type")).ToList();
        if (types.Count == 0) return "otherStyle";
        if (types.Any(t => t is "title" or "ctrTitle")) return "titleStyle";
        return types.Any(t => t is "dt" or "ftr" or "sldNum") ? "otherStyle" : "bodyStyle";
    }

    private void DrawShape(XElement e, int level)
    {
        var chain = Chain(e, level);
        var props = chain.Select(c => c.Element(Ns.P + "spPr")).OfType<XElement>().ToList();
        if (props.Select(p => BoxOf(p.Element(Ns.A + "xfrm"))).FirstOrDefault(b => b is not null) is not { } box) return;
        var style = e.Element(Ns.P + "style");

        canvas.Save();
        Transform(box, true);
        var geometry = props.SelectMany(p => p.Elements()).FirstOrDefault(x => x.Name.LocalName is "prstGeom" or "custGeom");
        using (var path = SlideGeometry.Build(geometry, box.Rect, out var open))
        {
            var fill = props.FirstOrDefault(HasFill);
            if (!open)
            {
                if (fill is not null) FillPath(path, box.Rect, fill, level, null);
                else if (style?.Element(Ns.A + "fillRef") is { } fr && fr.Num("idx") > 0 && _theme.Color(fr) is { } c) FillPath(path, c);
            }
            Stroke(path, props.Select(p => p.Element(Ns.A + "ln")).FirstOrDefault(l => l is not null), style?.Element(Ns.A + "lnRef"), box.Rect, open);
        }
        canvas.Restore();

        if (e.Element(Ns.P + "txBody") is not { } body) return;
        canvas.Save();
        Transform(box, false);
        var fontRef = style?.Element(Ns.A + "fontRef");
        DrawText(body, box.Rect, chain, _theme.Color(fontRef));
        canvas.Restore();
    }

    private static bool HasFill(XElement p) => p.Elements().Any(x => x.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill");

    private void FillPath(SKPath path, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawPath(path, paint);
    }

    private void FillPath(SKPath path, SKRect area, XElement holder, int level, SKColor? placeholder)
    {
        var fill = holder.Elements().FirstOrDefault(x => x.Name.LocalName is "noFill" or "solidFill" or "gradFill" or "blipFill" or "pattFill");
        switch (fill?.Name.LocalName)
        {
            case "solidFill" when _theme.Color(fill, placeholder) is { } c: FillPath(path, c); break;
            case "pattFill" when _theme.Color(fill.Element(Ns.A + "bgClr"), placeholder) is { } c: FillPath(path, c); break;
            case "gradFill":
                var stops = fill.Element(Ns.A + "gsLst")?.Elements(Ns.A + "gs").Select(g => (Pos: (float)(g.Num("pos") / 100000), Color: _theme.Color(g, placeholder) ?? SKColors.Transparent)).OrderBy(g => g.Pos).ToList() ?? [];
                if (stops.Count == 0) break;
                var colors = stops.Select(s => s.Color).ToArray();
                var pos = stops.Select(s => s.Pos).ToArray();
                SKShader shader;
                if (fill.Element(Ns.A + "path") is not null)
                    shader = SKShader.CreateRadialGradient(new SKPoint(area.MidX, area.MidY), MathF.Max(area.Width, area.Height) / 2, colors, pos, SKShaderTileMode.Clamp);
                else
                {
                    var a = fill.Element(Ns.A + "lin").Num("ang") / 60000 * Math.PI / 180;
                    float dx = (float)Math.Cos(a) * area.Width / 2, dy = (float)Math.Sin(a) * area.Height / 2;
                    shader = SKShader.CreateLinearGradient(new SKPoint(area.MidX - dx, area.MidY - dy), new SKPoint(area.MidX + dx, area.MidY + dy), colors, pos, SKShaderTileMode.Clamp);
                }
                using (shader)
                using (var paint = new SKPaint { Shader = shader, IsAntialias = true }) canvas.DrawPath(path, paint);
                break;
            case "blipFill":
                canvas.Save();
                canvas.ClipPath(path, SKClipOperation.Intersect, true);
                DrawBlip(fill, area, level);
                canvas.Restore();
                break;
        }
    }

    private void Stroke(SKPath path, XElement? ln, XElement? lnRef, SKRect area, bool open)
    {
        if (ln?.Element(Ns.A + "noFill") is not null) return;
        var color = _theme.Color(ln?.Element(Ns.A + "solidFill")) ?? (ln?.Element(Ns.A + "gradFill")?.Descendants(Ns.A + "gs").FirstOrDefault() is { } g ? _theme.Color(g) : null)
            ?? (lnRef is not null && lnRef.Num("idx") > 0 ? _theme.Color(lnRef) : null);
        if (color is null) return;
        var width = (float)Math.Max(0.5, ln?.Attribute("w") is not null ? ln.Num("w") / Emu : 1);
        using var paint = new SKPaint { Color = color.Value, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width };
        var dash = ln?.Element(Ns.A + "prstDash").Text("val");
        using var effect = dash switch
        {
            null or "solid" => null,
            "dot" or "sysDot" => SKPathEffect.CreateDash([width, width * 2], 0),
            "dashDot" or "lgDashDot" or "sysDashDot" => SKPathEffect.CreateDash([width * 4, width * 2, width, width * 2], 0),
            _ => SKPathEffect.CreateDash([width * 4, width * 3], 0)
        };
        paint.PathEffect = effect;
        canvas.DrawPath(path, paint);
        if (!open) return;
        paint.PathEffect = null;
        if (ln?.Element(Ns.A + "tailEnd").Text("type") is { } tail and not "none") Arrow(area.Right, area.Bottom, area.Left, area.Top, width, color.Value);
        if (ln?.Element(Ns.A + "headEnd").Text("type") is { } head and not "none") Arrow(area.Left, area.Top, area.Right, area.Bottom, width, color.Value);
    }

    private void Arrow(float x, float y, float fromX, float fromY, float width, SKColor color)
    {
        var a = Math.Atan2(y - fromY, x - fromX);
        var s = Math.Max(5, width * 3.5);
        using var b = new SKPathBuilder();
        b.MoveTo(x, y);
        b.LineTo((float)(x - s * Math.Cos(a - 0.45)), (float)(y - s * Math.Sin(a - 0.45)));
        b.LineTo((float)(x - s * Math.Cos(a + 0.45)), (float)(y - s * Math.Sin(a + 0.45)));
        b.Close();
        using var p = b.Detach();
        FillPath(p, color);
    }

    // ---- pictures and frames --------------------------------------------------------------------------------------

    private void DrawPicture(XElement e, int level)
    {
        var pr = e.Element(Ns.P + "spPr");
        var box = Chain(e, level).Select(c => BoxOf(c.Element(Ns.P + "spPr")?.Element(Ns.A + "xfrm"))).FirstOrDefault(b => b is not null);
        if (box is not { } b || e.Element(Ns.P + "blipFill") is not { } blip) return;
        canvas.Save();
        Transform(b, true);
        using var path = SlideGeometry.Build(pr?.Element(Ns.A + "prstGeom"), b.Rect, out _);
        canvas.Save();
        canvas.ClipPath(path, SKClipOperation.Intersect, true);
        DrawBlip(blip, b.Rect, level);
        canvas.Restore();
        Stroke(path, pr?.Element(Ns.A + "ln"), null, b.Rect, false);
        canvas.Restore();
    }

    private void DrawBlip(XElement blipFill, SKRect area, int level)
    {
        var id = blipFill.Element(Ns.A + "blip")?.Attribute(Ns.R + "embed")?.Value;
        if (id is null) return;
        if (ctx.Image(level, id) is not { } image) { Placeholder(area, "Görsel"); return; }
        var src = blipFill.Element(Ns.A + "srcRect");
        var from = new SKRect((float)(src.Num("l") / 100000 * image.Width), (float)(src.Num("t") / 100000 * image.Height),
            (float)((1 - src.Num("r") / 100000) * image.Width), (float)((1 - src.Num("b") / 100000) * image.Height));
        using var paint = new SKPaint { IsAntialias = true };
        if (blipFill.Element(Ns.A + "blip")!.Element(Ns.A + "alphaModFix") is { } alpha) paint.Color = SKColors.White.WithAlpha((byte)(alpha.Num("amt", 100000) / 100000 * 255));
        canvas.DrawImage(image, from, area, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
    }

    private void DrawFrame(XElement e, int level)
    {
        if (BoxOf(e.Element(Ns.P + "xfrm")) is not { } b) return;
        var data = e.Element(Ns.A + "graphic")?.Element(Ns.A + "graphicData");
        if (data?.Element(Ns.A + "tbl") is { } table) DrawTable(table, b.Rect, level);
        else
        {
            var uri = data.Text("uri") ?? "";
            Placeholder(b.Rect, uri.EndsWith("/chart") || uri.Contains("chartex") ? "Grafik" : uri.EndsWith("/diagram") ? "SmartArt" : "Gömülü nesne");
        }
    }

    private void Placeholder(SKRect r, string label)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(0x80, 0x88, 0x94, 0x28) };
        canvas.DrawRect(r, paint);
        paint.Color = new SKColor(0x80, 0x88, 0x94);
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 1;
        canvas.DrawRect(r, paint);
        paint.Style = SKPaintStyle.Fill;
        using var font = new SKFont(Fonts.Get("Segoe UI", false, false), Math.Clamp(r.Height / 10, 9, 16));
        canvas.DrawText($"{label} (PowerPoint'te görünür)", r.MidX, r.MidY + font.Size / 3, SKTextAlign.Center, font, paint);
    }

    private void DrawTable(XElement table, SKRect area, int level)
    {
        var widths = table.Element(Ns.A + "tblGrid")?.Elements(Ns.A + "gridCol").Select(c => c.Num("w") / Emu).ToArray() ?? [];
        var pr = table.Element(Ns.A + "tblPr");
        var styled = pr?.Element(Ns.A + "tableStyleId") is not null;
        var rows = table.Elements(Ns.A + "tr").ToList();
        double y = area.Top;
        for (var r = 0; r < rows.Count; r++)
        {
            var cells = rows[r].Elements(Ns.A + "tc").ToList();
            var height = rows[r].Num("h") / Emu;
            for (var c = 0; c < cells.Count && c < widths.Length; c++)
                if (cells[c].Element(Ns.A + "txBody") is { } t && !cells[c].Flag("vMerge") && cells[c].Num("rowSpan", 1) <= 1)
                    height = Math.Max(height, LayoutText(t, Math.Max(10, SpanWidth(c, cells[c]) - 14.4), [], null, 1, styled && r == 0).Sum(l => l.Height) + 7.2);
            double x = area.Left;
            for (var c = 0; c < cells.Count && c < widths.Length; c++)
            {
                var cell = cells[c];
                if (!cell.Flag("hMerge") && !cell.Flag("vMerge"))
                {
                    var h = height + Enumerable.Range(r + 1, Math.Max(0, (int)cell.Num("rowSpan", 1) - 1)).Where(k => k < rows.Count).Sum(k => rows[k].Num("h") / Emu);
                    var rect = SKRect.Create((float)x, (float)y, (float)SpanWidth(c, cell), (float)h);
                    var header = styled && r == 0 && pr.Flag("firstRow");
                    var cp = cell.Element(Ns.A + "tcPr");
                    using var path = Rect(rect);
                    if (cp is not null && HasFill(cp)) FillPath(path, rect, cp, level, null);
                    else if (header) FillPath(path, _theme.Scheme("accent1"));
                    else if (styled) FillPath(path, SlideTheme.Mix(_theme.Scheme("accent1"), SKColors.White, pr.Flag("bandRow") && r % 2 == 1 ? 0.8 : 0.9));
                    using var line = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = styled ? 1 : 0.75f, Color = styled ? SKColors.White : new SKColor(0x80, 0x80, 0x80), IsAntialias = true };
                    canvas.DrawRect(rect, line);
                    if (cell.Element(Ns.A + "txBody") is { } body)
                        DrawText(body, rect, [], header ? SKColors.White : null, cp, header);
                }
                x += widths[c];
            }
            y += height;
        }

        double SpanWidth(int c, XElement cell) => widths.Skip(c).Take(Math.Max(1, (int)cell.Num("gridSpan", 1))).Sum();
    }

    // ---- text -----------------------------------------------------------------------------------------------------

    private sealed record Word(string Text, SKFont Font, SKColor Color, bool Underline, bool Strike, float Width, float Rise);
    private sealed record TextLine(List<Word> Words, double Height, double Ascent, TextAlign Align, double Left, double Width, bool Last);

    private void DrawText(XElement body, SKRect rect, List<XElement> chain, SKColor? color, XElement? cell = null, bool bold = false)
    {
        var bodies = chain.Select(c => c.Element(Ns.P + "txBody")?.Element(Ns.A + "bodyPr")).Prepend(body.Element(Ns.A + "bodyPr")).Prepend(cell).OfType<XElement>().ToList();
        string? Attr(string name) => bodies.Select(b => b.Text(name)).FirstOrDefault(v => v is not null);
        double Inset(string name, string cellName, double d) => (double.TryParse(cell is null ? Attr(name) : cell.Text(cellName), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : d) / Emu;

        var inner = new SKRect(rect.Left + (float)Inset("lIns", "marL", 91440), rect.Top + (float)Inset("tIns", "marT", 45720),
            rect.Right - (float)Inset("rIns", "marR", 91440), rect.Bottom - (float)Inset("bIns", "marB", 45720));
        var vertical = Attr("vert");
        canvas.Save();
        if (vertical is "vert" or "vert270")
        {
            canvas.RotateDegrees(vertical == "vert" ? 90 : -90, rect.MidX, rect.MidY);
            inner = SKRect.Create(rect.MidX - inner.Height / 2, rect.MidY - inner.Width / 2, inner.Height, inner.Width);
        }

        var fit = bodies.Select(b => b.Element(Ns.A + "normAutofit")).FirstOrDefault(f => f is not null);
        var scale = fit.Num("fontScale", 100000) / 100000;
        var wrap = Attr("wrap") != "none";
        var width = wrap ? Math.Max(4, inner.Width) : 10000;
        var lines = LayoutText(body, width, chain, color, scale, bold);
        for (var i = 0; fit is not null && i < 12 && lines.Sum(l => l.Height) > inner.Height + 1; i++)
            lines = LayoutText(body, width, chain, color, scale *= 0.94, bold);

        var total = lines.Sum(l => l.Height);
        var y = Attr("anchor") switch
        {
            "ctr" => inner.MidY - total / 2,
            "b" => inner.Bottom - total,
            _ => inner.Top
        };
        using var paint = new SKPaint { IsAntialias = true };
        foreach (var l in lines)
        {
            double used = l.Words.Sum(w => w.Width);
            var free = (wrap ? inner.Width : used + l.Left) - l.Left - used;
            var x = inner.Left + l.Left + (l.Align switch { TextAlign.Center => free / 2, TextAlign.Right => free, _ => 0 });
            if (!wrap && l.Align == TextAlign.Center) x = inner.MidX - used / 2;
            var gaps = l.Words.Count(w => w.Text == " ");
            var extra = l is { Align: TextAlign.Justify, Last: false } && gaps > 0 && free > 0 ? free / gaps : 0;
            foreach (var w in l.Words)
            {
                paint.Color = w.Color;
                float px = (float)x, by = (float)(y + l.Ascent) + w.Rise;
                if (w.Text != " ") canvas.DrawText(w.Text, px, by, SKTextAlign.Left, w.Font, paint);
                var adv = w.Width + (w.Text == " " ? extra : 0);
                paint.StrokeWidth = Math.Max(0.6f, w.Font.Size / 18);
                if (w.Underline) canvas.DrawLine(px, by + w.Font.Size * 0.12f, (float)(px + adv), by + w.Font.Size * 0.12f, paint);
                if (w.Strike) canvas.DrawLine(px, by - w.Font.Size * 0.28f, (float)(px + adv), by - w.Font.Size * 0.28f, paint);
                x += adv;
            }
            y += l.Height;
        }
        canvas.Restore();
    }

    private List<TextLine> LayoutText(XElement body, double width, List<XElement> chain, SKColor? shapeColor, double scale, bool bold)
    {
        var result = new List<TextLine>();
        var numbering = new Dictionary<int, int>();
        var masterStyle = ctx.Master?.Element(Ns.P + "txStyles")?.Element(Ns.P + (chain.Count == 0 ? "otherStyle" : StyleKind(chain)));
        var defaults = ctx.Presentation?.Element(Ns.P + "defaultTextStyle");
        var first = true;
        foreach (var p in body.Elements(Ns.A + "p"))
        {
            var ppr = p.Element(Ns.A + "pPr");
            var level = (int)Math.Clamp(ppr.Num("lvl"), 0, 8);
            var name = Ns.A + $"lvl{level + 1}pPr";
            // Nearest definition first.
            var sources = new List<XElement?> { ppr, body.Element(Ns.A + "lstStyle")?.Element(name) };
            sources.AddRange(chain.Skip(1).Select(c => c.Element(Ns.P + "txBody")?.Element(Ns.A + "lstStyle")?.Element(name)));
            sources.Add(masterStyle?.Element(name));
            sources.Add(defaults?.Element(name));
            var para = sources.OfType<XElement>().ToList();
            string? PAttr(string n) => para.Select(s => s.Text(n)).FirstOrDefault(v => v is not null);
            double PNum(string n) => double.TryParse(PAttr(n), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v / Emu : 0;
            XElement? PElement(params string[] names) => para.SelectMany(s => s.Elements()).FirstOrDefault(x => names.Contains(x.Name.LocalName));

            var runDefaults = para.Select(s => s.Element(Ns.A + "defRPr")).OfType<XElement>().ToList();
            var align = PAttr("algn") switch { "ctr" => TextAlign.Center, "r" => TextAlign.Right, "just" => TextAlign.Justify, _ => TextAlign.Left };
            double left = PNum("marL"), indent = PNum("indent");

            var words = new List<Word>();
            foreach (var r in p.Elements())
            {
                var rpr = r.Element(Ns.A + "rPr");
                if (r.Name == Ns.A + "br") words.Add(MakeWord("\n", rpr));
                else if (r.Name == Ns.A + "r" || r.Name == Ns.A + "fld")
                {
                    var text = r.Name == Ns.A + "fld" && r.Text("type") == "slidenum" ? ctx.Number.ToString(CultureInfo.InvariantCulture) : r.Element(Ns.A + "t")?.Value ?? "";
                    if (Style(rpr, "cap") == "all") text = text.ToUpper(Common.TurkishText.Culture);
                    foreach (var token in Split(text)) words.Add(MakeWord(token, rpr));
                }
            }

            var sample = words.Count > 0 ? words[0] : MakeWord("", p.Element(Ns.A + "endParaRPr"));
            Word? bullet = null;
            var bu = PElement("buNone", "buChar", "buAutoNum", "buBlip");
            if (words.Count > 0 && bu is not null && bu.Name.LocalName != "buNone")
            {
                string mark;
                if (bu.Name.LocalName == "buAutoNum")
                {
                    var n = numbering[level] = numbering.TryGetValue(level, out var k) ? k + 1 : (int)bu.Num("startAt", 1);
                    var type = bu.Text("type") ?? "";
                    mark = DocxStyles.FormatNumber(n, type.StartsWith("alphaLc") ? "lowerLetter" : type.StartsWith("alphaUc") ? "upperLetter"
                        : type.StartsWith("romanLc") ? "lowerRoman" : type.StartsWith("romanUc") ? "upperRoman" : "decimal") + (type.EndsWith("ParenR") ? ")" : ".");
                }
                else
                {
                    mark = bu.Text("char") ?? "•";
                    var symbol = PElement("buFont").Text("typeface") ?? "";
                    if (symbol.Contains("Wingdings") || symbol.Contains("Symbol")) mark = mark switch { "ü" => "✓", "Ø" => "➢", "à" or "è" => "→", "q" or "o" => "▫", _ => "•" };
                }
                var bc = _theme.Color(PElement("buClr"));
                bullet = sample with { Text = mark, Color = bc ?? sample.Color, Underline = false, Strike = false, Rise = 0 };
                if (!bullet.Font.ContainsGlyphs(mark) && Fonts.ForCharacter(char.ConvertToUtf32(mark, 0)) is { } tf) bullet = bullet with { Font = new SKFont(tf, bullet.Font.Size) };
                bullet = bullet with { Width = bullet.Font.MeasureText(mark) };
            }
            else if (words.Count > 0) numbering.Remove(level);

            double Spacing(string n, double size) => PElement(n) is { } s
                ? s.Element(Ns.A + "spcPts") is { } pts ? pts.Num("val") / 100 * scale : s.Element(Ns.A + "spcPct").Num("val") / 100000 * size * 1.2 : 0;
            var before = first ? 0 : Spacing("spcBef", sample.Font.Size);
            var after = Spacing("spcAft", sample.Font.Size);
            var ls = PElement("lnSpc");
            var linePct = ls?.Element(Ns.A + "spcPct").Num("val", 100000) / 100000 ?? 1;
            var linePts = ls?.Element(Ns.A + "spcPts") is { } exact ? exact.Num("val") / 100 * scale : 0;
            first = false;

            var line = new List<Word>();
            var lineLeft = left + indent;
            double x = 0;
            if (bullet is not null)
            {
                line.Add(bullet);
                var gap = Math.Max(3, -indent - bullet.Width);
                line.Add(bullet with { Text = "", Width = (float)gap });
                x = bullet.Width + gap;
            }
            else if (indent < 0) lineLeft = left + indent;
            var produced = 0;
            void Close(bool last)
            {
                while (line.Count > 0 && line[^1].Text == " ") line.RemoveAt(line.Count - 1);
                var measured = line.Count > 0 ? line : [sample];
                var ascent = measured.Max(w => -w.Font.Metrics.Ascent);
                var descent = measured.Max(w => w.Font.Metrics.Descent + w.Font.Metrics.Leading);
                var h = linePts > 0 ? linePts : (ascent + descent) * linePct;
                var top = produced++ == 0 ? before : 0;
                result.Add(new TextLine(line, top + h + (last ? after : 0), top + ascent + (h - ascent - descent) * (linePts > 0 ? 0.5 : 1), align, lineLeft, width, last));
                line = [];
                lineLeft = left;
                x = 0;
            }
            foreach (var w in words)
            {
                if (w.Text == "\n") { Close(true); continue; }
                if (w.Text != " " && x + w.Width > width - lineLeft + 0.5 && line.Any(z => z.Text is not ("" or " ")) && line.Count > (bullet is not null && produced == 0 ? 2 : 0)) Close(false);
                if (w.Text == " " && line.Count == 0 && produced > 0) continue;
                line.Add(w);
                x += w.Width;
            }
            Close(true);

            string? Style(XElement? rpr, string attribute) => rpr.Text(attribute) ?? runDefaults.Select(d => d.Text(attribute)).FirstOrDefault(v => v is not null);

            Word MakeWord(string text, XElement? rpr)
            {
                var all = runDefaults.Prepend(rpr!).Where(z => z is not null).ToList();
                var size = double.TryParse(Style(rpr, "sz"), NumberStyles.Float, CultureInfo.InvariantCulture, out var sz) ? sz / 100 : 18;
                var baseline = double.TryParse(Style(rpr, "baseline"), NumberStyles.Float, CultureInfo.InvariantCulture, out var bl) ? bl / 100000 : 0;
                var own = _theme.Color(rpr?.Element(Ns.A + "solidFill"));
                var color = own ?? shapeColor ?? all.Select(a => _theme.Color(a.Element(Ns.A + "solidFill"))).FirstOrDefault(c => c is not null)
                    ?? (rpr?.Element(Ns.A + "gradFill")?.Descendants(Ns.A + "gs").FirstOrDefault() is { } g ? _theme.Color(g) : null) ?? _theme.Scheme("tx1");
                if (rpr?.Element(Ns.A + "hlinkClick") is not null && own is null) color = _theme.Scheme("hlink");
                var family = _theme.Font(all.Select(a => a.Element(Ns.A + "latin").Text("typeface")).FirstOrDefault(t => t is not null));
                var b = bold || Style(rpr, "b") is "1" or "true";
                var tf = Fonts.Get(family, b, Style(rpr, "i") is "1" or "true");
                var font = new SKFont(tf, (float)Math.Max(1, size * scale * (baseline != 0 ? 0.66 : 1))) { Subpixel = true };
                if (text.Length > 0 && text is not ("\n" or " ") && !font.ContainsGlyphs(text) && Fonts.ForCharacter(char.ConvertToUtf32(text, 0)) is { } other)
                    font = new SKFont(other, font.Size) { Subpixel = true };
                return new Word(text, font, color, Style(rpr, "u") is { } u and not "none" || rpr?.Element(Ns.A + "hlinkClick") is not null, Style(rpr, "strike") is { } s and not "noStrike",
                    text is "" or "\n" ? 0 : font.MeasureText(text), (float)(-baseline * size * scale));
            }
        }
        return result;
    }

    private static IEnumerable<string> Split(string text)
    {
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] is not (' ' or '\t' or '\n' or '\v')) continue;
            if (i > start) yield return text[start..i];
            if (i < text.Length) yield return text[i] is '\n' or '\v' ? "\n" : " ";
            start = i + 1;
        }
    }
}
