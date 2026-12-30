using System.Globalization;
using System.Xml.Linq;
using SkiaSharp;

namespace DocuMind.Core.Slides;

/// <summary>Outlines for the common preset shapes and for custom freeform geometry.</summary>
internal static class SlideGeometry
{
    public static SKPath Build(XElement? geometry, SKRect r, out bool open)
    {
        using var b = new SKPathBuilder();
        open = false;
        if (geometry?.Name.LocalName == "custGeom") Custom(geometry, r, b);
        else open = Preset(geometry.Text("prst") ?? "rect", geometry, r, b);
        return b.Detach();
    }

    private static bool Preset(string kind, XElement? g, SKRect r, SKPathBuilder b)
    {
        float w = r.Width, h = r.Height, m = Math.Min(w, h);
        float Adj(string name, double d)
        {
            var f = g?.Element(Ns.A + "avLst")?.Elements(Ns.A + "gd").FirstOrDefault(x => x.Text("name") == name).Text("fmla");
            return (float)((f is not null && double.TryParse(f.Replace("val ", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : d) / 100000);
        }
        void Poly(params (double X, double Y)[] pts)
        {
            b.MoveTo((float)(r.Left + pts[0].X), (float)(r.Top + pts[0].Y));
            foreach (var (x, y) in pts.Skip(1)) b.LineTo((float)(r.Left + x), (float)(r.Top + y));
            b.Close();
        }
        switch (kind)
        {
            case "line" or "straightConnector1":
                b.MoveTo(r.Left, r.Top);
                b.LineTo(r.Right, r.Bottom);
                return true;
            case "bentConnector2":
                b.MoveTo(r.Left, r.Top); b.LineTo(r.Right, r.Top); b.LineTo(r.Right, r.Bottom);
                return true;
            case "bentConnector3" or "bentConnector4" or "bentConnector5":
                var mid = r.Left + w * Adj("adj1", 50000);
                b.MoveTo(r.Left, r.Top); b.LineTo(mid, r.Top); b.LineTo(mid, r.Bottom); b.LineTo(r.Right, r.Bottom);
                return true;
            case "curvedConnector2" or "curvedConnector3" or "curvedConnector4":
                b.MoveTo(r.Left, r.Top); b.CubicTo(r.MidX, r.Top, r.MidX, r.Bottom, r.Right, r.Bottom);
                return true;
            case "ellipse" or "flowChartConnector": b.AddOval(r); break;
            case "roundRect" or "flowChartAlternateProcess" or "wedgeRoundRectCallout":
                var rad = m * Math.Clamp(kind == "roundRect" ? Adj("adj", 16667) : 0.16667f, 0, 0.5f);
                b.AddRoundRect(new SKRoundRect(r, rad, rad));
                break;
            case "flowChartTerminator": b.AddRoundRect(new SKRoundRect(r, m / 2, m / 2)); break;
            case "round2SameRect":
                var rr = new SKRoundRect();
                float a1 = m * Math.Clamp(Adj("adj1", 16667), 0, 0.5f), a2 = m * Math.Clamp(Adj("adj2", 0), 0, 0.5f);
                rr.SetRectRadii(r, [new(a1, a1), new(a1, a1), new(a2, a2), new(a2, a2)]);
                b.AddRoundRect(rr);
                break;
            case "round1Rect":
                var r1 = new SKRoundRect();
                var a = m * Math.Clamp(Adj("adj", 16667), 0, 0.5f);
                r1.SetRectRadii(r, [new(0, 0), new(a, a), new(0, 0), new(0, 0)]);
                b.AddRoundRect(r1);
                break;
            case "triangle" or "flowChartExtract": Poly((w * Adj("adj", 50000), 0), (w, h), (0, h)); break;
            case "rtTriangle": Poly((0, 0), (w, h), (0, h)); break;
            case "diamond" or "flowChartDecision": Poly((w / 2, 0), (w, h / 2), (w / 2, h), (0, h / 2)); break;
            case "parallelogram" or "flowChartInputOutput": { var d = m * Adj("adj", 25000); Poly((d, 0), (w, 0), (w - d, h), (0, h)); break; }
            case "trapezoid": { var d = m * Adj("adj", 25000); Poly((d, 0), (w - d, 0), (w, h), (0, h)); break; }
            case "hexagon": { var d = m * Adj("adj", 25000); Poly((d, 0), (w - d, 0), (w, h / 2), (w - d, h), (d, h), (0, h / 2)); break; }
            case "octagon": { var d = m * Adj("adj", 29289); Poly((d, 0), (w - d, 0), (w, d), (w, h - d), (w - d, h), (d, h), (0, h - d), (0, d)); break; }
            case "pentagon": Poly((w / 2, 0), (w, h * 0.382), (w * 0.809, h), (w * 0.191, h), (0, h * 0.382)); break;
            case "homePlate": { var d = m * Adj("adj", 50000); Poly((0, 0), (w - d, 0), (w, h / 2), (w - d, h), (0, h)); break; }
            case "chevron": { var d = m * Adj("adj", 50000); Poly((0, 0), (w - d, 0), (w, h / 2), (w - d, h), (0, h), (d, h / 2)); break; }
            case "rightArrow": { double t = h * (1 - Adj("adj1", 50000)) / 2, d = m * Adj("adj2", 50000); Poly((0, t), (w - d, t), (w - d, 0), (w, h / 2), (w - d, h), (w - d, h - t), (0, h - t)); break; }
            case "leftArrow": { double t = h * (1 - Adj("adj1", 50000)) / 2, d = m * Adj("adj2", 50000); Poly((w, t), (d, t), (d, 0), (0, h / 2), (d, h), (d, h - t), (w, h - t)); break; }
            case "downArrow": { double t = w * (1 - Adj("adj1", 50000)) / 2, d = m * Adj("adj2", 50000); Poly((t, 0), (w - t, 0), (w - t, h - d), (w, h - d), (w / 2, h), (0, h - d), (t, h - d)); break; }
            case "upArrow": { double t = w * (1 - Adj("adj1", 50000)) / 2, d = m * Adj("adj2", 50000); Poly((t, h), (w - t, h), (w - t, d), (w, d), (w / 2, 0), (0, d), (t, d)); break; }
            case "plus" or "mathPlus": { var d = m * Adj("adj", 25000); Poly((d, 0), (w - d, 0), (w - d, d), (w, d), (w, h - d), (w - d, h - d), (w - d, h), (d, h), (d, h - d), (0, h - d), (0, d), (d, d)); break; }
            case "star5" or "star4" or "star6" or "star8":
                var n = kind[4] - '0';
                var pts = new (double, double)[n * 2];
                for (var i = 0; i < pts.Length; i++)
                {
                    var k = i % 2 == 0 ? 0.5 : 0.21;
                    var t = -Math.PI / 2 + i * Math.PI / n;
                    pts[i] = (w / 2 + w * k * Math.Cos(t), h / 2 + h * k * Math.Sin(t));
                }
                Poly(pts);
                break;
            default: b.AddRect(r); break;
        }
        return false;
    }

    private static void Custom(XElement g, SKRect r, SKPathBuilder b)
    {
        foreach (var path in g.Element(Ns.A + "pathLst")?.Elements(Ns.A + "path") ?? [])
        {
            double pw = path.Num("w"), ph = path.Num("h");
            double w = pw > 0 ? pw : r.Width * 12700, h = ph > 0 ? ph : r.Height * 12700;
            var guides = new Dictionary<string, double> { ["l"] = 0, ["t"] = 0, ["r"] = w, ["b"] = h, ["w"] = w, ["h"] = h, ["hc"] = w / 2, ["vc"] = h / 2, ["ss"] = Math.Min(w, h), ["wd2"] = w / 2, ["hd2"] = h / 2 };
            foreach (var gd in (g.Element(Ns.A + "avLst")?.Elements() ?? []).Concat(g.Element(Ns.A + "gdLst")?.Elements() ?? []))
                if (gd.Text("name") is { } name) guides[name] = Formula(gd.Text("fmla") ?? "", guides);

            double V(string? s) => s is null ? 0 : double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : guides.GetValueOrDefault(s);
            SKPoint Pt(XElement e) => new((float)(r.Left + V(e.Text("x")) / w * r.Width), (float)(r.Top + V(e.Text("y")) / h * r.Height));
            var last = new SKPoint(r.Left, r.Top);
            foreach (var c in path.Elements())
            {
                var p = c.Elements(Ns.A + "pt").Select(Pt).ToArray();
                switch (c.Name.LocalName)
                {
                    case "moveTo" when p.Length > 0: b.MoveTo(last = p[0]); break;
                    case "lnTo" when p.Length > 0: b.LineTo(last = p[0]); break;
                    case "cubicBezTo" when p.Length == 3: b.CubicTo(p[0], p[1], last = p[2]); break;
                    case "quadBezTo" when p.Length == 2: b.QuadTo(p[0], last = p[1]); break;
                    case "arcTo":
                        double wr = V(c.Text("wR")) / w * r.Width, hr = V(c.Text("hR")) / h * r.Height, st = V(c.Text("stAng")) / 60000, sw = V(c.Text("swAng")) / 60000;
                        double sa = st * Math.PI / 180, ea = (st + sw) * Math.PI / 180;
                        double cx = last.X - wr * Math.Cos(sa), cy = last.Y - hr * Math.Sin(sa);
                        b.ArcTo(new SKRect((float)(cx - wr), (float)(cy - hr), (float)(cx + wr), (float)(cy + hr)), (float)st, (float)Math.Clamp(sw, -359.9, 359.9), false);
                        last = new SKPoint((float)(cx + wr * Math.Cos(ea)), (float)(cy + hr * Math.Sin(ea)));
                        break;
                    case "close": b.Close(); break;
                }
            }
        }
    }

    private static double Formula(string f, Dictionary<string, double> guides)
    {
        var t = f.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double A(int i) => i >= t.Length ? 0 : double.TryParse(t[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : guides.GetValueOrDefault(t[i]);
        return t.Length == 0 ? 0 : t[0] switch
        {
            "val" => A(1),
            "*/" => A(3) == 0 ? 0 : A(1) * A(2) / A(3),
            "+-" => A(1) + A(2) - A(3),
            "+/" => A(3) == 0 ? 0 : (A(1) + A(2)) / A(3),
            "abs" => Math.Abs(A(1)),
            "max" => Math.Max(A(1), A(2)),
            "min" => Math.Min(A(1), A(2)),
            "pin" => Math.Clamp(A(2), Math.Min(A(1), A(3)), Math.Max(A(1), A(3))),
            "sqrt" => Math.Sqrt(Math.Max(0, A(1))),
            "?:" => A(1) > 0 ? A(2) : A(3),
            _ => 0
        };
    }
}
