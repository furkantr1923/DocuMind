using System.Buffers.Binary;
using System.Text;
using DocuMind.Core.Common;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using NPOI.POIFS.FileSystem;
using SkiaSharp;
using A = DocumentFormat.OpenXml.Drawing;

namespace DocuMind.Core.Slides;

/// <summary>
/// Reads PowerPoint 97-2003 files: slides in order, text with its position, shape colours and pictures. The result is a
/// simplified PPTX; animations, charts and master designs of the old file are not carried over.
/// </summary>
internal sealed class PptReader
{
    private const int DocumentRecord = 1000, DocumentAtom = 1001, SlideRecord = 1006, SlidePersist = 1011, Drawing = 1036, OutlineRef = 3998,
        TextHeader = 3999, TextChars = 4000, TextBytes = 4008, SlideList = 4080, UserEdit = 4085, PersistDirectory = 6002,
        GroupContainer = 0xF003, ShapeContainer = 0xF004, GroupRect = 0xF009, ShapeInfo = 0xF00A, Options = 0xF00B, ClientText = 0xF00D,
        ChildAnchor = 0xF00F, ClientAnchor = 0xF010, StoreContainer = 0xF001, StoreEntry = 0xF007;
    private const long EmuPerUnit = 914400 / 576;

    private readonly record struct Rec(int Type, int Instance, int Version, int Start, int Length)
    {
        public int End => Start + Length;
    }
    private readonly record struct Rect(double X, double Y, double W, double H);
    private sealed record Item(Rect Box, string Text, bool Title, bool Body, int Picture, string? Fill, string? Line, bool Ellipse);

    private readonly byte[] _doc;
    private readonly byte[] _pictures;
    private readonly Dictionary<int, int> _persist = [];
    private readonly List<(int Offset, int Length)> _store = [];
    private double _width = 5760, _height = 4320;

    public static void ToPptx(string source, string destination)
    {
        try { new PptReader(source).Write(destination); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or KeyNotFoundException or OfficeXmlFileException or NotOLE2FileException or FileNotFoundException { FileName: null })
        {
            throw new DocuMindException("PPT dosyası bozuk ya da geçerli değil.", e);
        }
    }

    private PptReader(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var ole = new POIFSFileSystem(s);
        byte[]? Read(string name)
        {
            if (!ole.Root.HasEntry(name)) return null;
            using var i = ole.CreateDocumentInputStream(name);
            var data = new byte[((DocumentEntry)ole.Root.GetEntry(name)).Size];
            var at = 0;
            while (at < data.Length && i.Read(data, at, data.Length - at) is > 0 and var n) at += n;
            return data;
        }
        _doc = Read("PowerPoint Document") ?? throw new DocuMindException("Bu dosyada PowerPoint içeriği yok.");
        _pictures = Read("Pictures") ?? [];
        var user = Read("Current User") ?? throw new DocuMindException("PPT dosyası bozuk ya da geçerli değil.");
        if (user.Length >= 16 && BinaryPrimitives.ReadUInt32LittleEndian(user.AsSpan(12)) == 0xF3D1C4DF) throw Encrypted();

        for (var edit = I32(user, 16); edit > 0;)
        {
            var e = Header(edit);
            if (e.Type != UserEdit) break;
            if (e.Length >= 32) throw Encrypted();
            ReadDirectory(I32(_doc, e.Start + 12));
            _documentId ??= I32(_doc, e.Start + 16);
            var previous = I32(_doc, e.Start + 8);
            if (previous >= edit) break;
            edit = previous;
        }
    }

    private int? _documentId;
    private static DocuMindException Encrypted() => new("Bu dosya parola korumalı. Parolayı PowerPoint içinde kaldırıp yeniden deneyin.");

    private static int I32(byte[] b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));
    private int I16(int at) => BinaryPrimitives.ReadInt16LittleEndian(_doc.AsSpan(at));

    private Rec Header(int at)
    {
        int vi = BinaryPrimitives.ReadUInt16LittleEndian(_doc.AsSpan(at)), type = BinaryPrimitives.ReadUInt16LittleEndian(_doc.AsSpan(at + 2)), len = I32(_doc, at + 4);
        if (len < 0 || at + 8 + (long)len > _doc.Length) throw new ArgumentOutOfRangeException(nameof(at));
        return new Rec(type, vi >> 4, vi & 15, at + 8, len);
    }

    private IEnumerable<Rec> Children(Rec r)
    {
        for (var at = r.Start; at + 8 <= r.End;)
        {
            var c = Header(at);
            yield return c;
            at = c.End;
        }
    }

    private void ReadDirectory(int at)
    {
        var d = Header(at);
        if (d.Type != PersistDirectory) return;
        for (var p = d.Start; p + 4 <= d.End;)
        {
            var head = (uint)I32(_doc, p);
            p += 4;
            int id = (int)(head & 0xFFFFF), n = (int)(head >> 20);
            for (var i = 0; i < n; i++, p += 4) _persist.TryAdd(id + i, I32(_doc, p)); // newest edit wins
        }
    }

    // ---- slides ---------------------------------------------------------------------------------------------------

    private List<List<Item>> ReadSlides()
    {
        var document = Header(_persist[_documentId ?? 1]);
        if (document.Type != DocumentRecord) throw new ArgumentOutOfRangeException(nameof(document));
        var slides = new List<List<Item>>();
        foreach (var c in Children(document))
        {
            if (c.Type == DocumentAtom) (_width, _height) = (I32(_doc, c.Start), I32(_doc, c.Start + 4));
            else if (c.Type == 1035) foreach (var store in Descend(c).Where(x => x.Type == StoreEntry)) _store.Add((I32(_doc, store.Start + 28), I32(_doc, store.Start + 20)));
        }
        foreach (var list in Children(document).Where(c => c is { Type: SlideList, Instance: 0 }))
        {
            var outline = new List<(int Kind, string Text)>();
            var slide = 0;
            void Flush()
            {
                if (slide != 0 && _persist.TryGetValue(slide, out var at) && Header(at) is { Type: SlideRecord } r) slides.Add(ReadSlide(r, outline));
                outline = [];
            }
            foreach (var c in Children(list))
            {
                if (c.Type == SlidePersist) { Flush(); slide = I32(_doc, c.Start); }
                else if (c.Type == TextHeader) outline.Add((I32(_doc, c.Start), ""));
                else if (c.Type is TextChars or TextBytes && outline.Count > 0) outline[^1] = (outline[^1].Kind, TextOf(c));
            }
            Flush();
        }
        return slides;
    }

    private IEnumerable<Rec> Descend(Rec r)
    {
        foreach (var c in Children(r))
        {
            yield return c;
            if (c.Version == 15) foreach (var d in Descend(c)) yield return d;
        }
    }

    private string TextOf(Rec r)
    {
        var text = r.Type == TextChars ? Encoding.Unicode.GetString(_doc, r.Start, r.Length) : Encoding.Latin1.GetString(_doc, r.Start, r.Length);
        return text.Replace('\r', '\n').TrimEnd('\n');
    }

    private List<Item> ReadSlide(Rec slide, List<(int Kind, string Text)> outline)
    {
        var items = new List<Item>();
        foreach (var d in Children(slide).Where(c => c.Type == Drawing))
            foreach (var dg in Children(d))
                foreach (var g in Children(dg).Where(c => c.Type == GroupContainer)) ReadGroup(g, null, outline, items, true);
        return items;
    }

    private void ReadGroup(Rec group, Func<Rect, Rect>? map, List<(int, string)> outline, List<Item> items, bool root)
    {
        var first = true;
        var inner = map;
        foreach (var c in Children(group))
        {
            if (c.Type == ShapeContainer)
            {
                if (first && !root && Children(c).FirstOrDefault(x => x.Type == GroupRect) is { Type: GroupRect } gr && Anchor(c, map) is { } outer)
                {
                    double l = I32(_doc, gr.Start), t = I32(_doc, gr.Start + 4), w = Math.Max(1, I32(_doc, gr.Start + 8) - l), h = Math.Max(1, I32(_doc, gr.Start + 12) - t);
                    inner = r => new Rect(outer.X + (r.X - l) / w * outer.W, outer.Y + (r.Y - t) / h * outer.H, r.W / w * outer.W, r.H / h * outer.H);
                }
                else if (!first && ReadShape(c, inner, outline) is { } item) items.Add(item);
                first = false;
            }
            else if (c.Type == GroupContainer) ReadGroup(c, inner, outline, items, false);
        }
    }

    private Rect? Anchor(Rec shape, Func<Rect, Rect>? map)
    {
        foreach (var c in Children(shape))
        {
            if (c.Type == ClientAnchor && c.Length == 8)
            {
                int t = I16(c.Start), l = I16(c.Start + 2), r = I16(c.Start + 4), b = I16(c.Start + 6);
                return new Rect(l, t, r - l, b - t);
            }
            if (c.Type == ClientAnchor && c.Length >= 16)
            {
                int t = I32(_doc, c.Start), l = I32(_doc, c.Start + 4), r = I32(_doc, c.Start + 8), b = I32(_doc, c.Start + 12);
                return new Rect(l, t, r - l, b - t);
            }
            if (c.Type == ChildAnchor)
            {
                int l = I32(_doc, c.Start), t = I32(_doc, c.Start + 4), r = I32(_doc, c.Start + 8), b = I32(_doc, c.Start + 12);
                var rect = new Rect(l, t, r - l, b - t);
                return map?.Invoke(rect) ?? rect;
            }
        }
        return null;
    }

    private Item? ReadShape(Rec shape, Func<Rect, Rect>? map, List<(int Kind, string Text)> outline)
    {
        if (Anchor(shape, map) is not { } box) return null;
        var text = "";
        int kind = -1, picture = 0, form = 0;
        var options = new Dictionary<int, uint>();
        foreach (var c in Children(shape))
        {
            if (c.Type == ShapeInfo) form = c.Instance;
            else if (c.Type == Options)
                for (var i = 0; i < c.Instance; i++)
                {
                    var id = BinaryPrimitives.ReadUInt16LittleEndian(_doc.AsSpan(c.Start + i * 6));
                    options[id & 0x3FFF] = (uint)I32(_doc, c.Start + i * 6 + 2);
                }
            else if (c.Type == ClientText)
                foreach (var t in Children(c))
                {
                    if (t.Type == OutlineRef && I32(_doc, t.Start) is var n && n >= 0 && n < outline.Count) (kind, text) = outline[n];
                    else if (t.Type == TextHeader) kind = I32(_doc, t.Start);
                    else if (t.Type is TextChars or TextBytes) text = TextOf(t);
                }
        }
        if (options.TryGetValue(260, out var pib)) picture = (int)pib;
        var fill = Visible(options, 447) ? Color(options, 385) : null;
        var line = Visible(options, 511) ? Color(options, 448) : null;
        if (text.Trim().Length == 0 && picture == 0 && fill is null && line is null) return null;
        return new Item(box, text, kind is 0 or 6, kind is 1 or 5 or 7 or 8, picture, fill, line, form == 3);
    }

    /// <summary>Boolean groups store a "use" bit 16 positions above the value.</summary>
    private static bool Visible(Dictionary<int, uint> o, int group)
        => !o.TryGetValue(group, out var v) || (group == 447 ? (v & 0x100000) == 0 || (v & 0x10) != 0 : (v & 0x80000) == 0 || (v & 0x8) != 0);

    private static string? Color(Dictionary<int, uint> o, int id)
        => o.TryGetValue(id, out var c) && c >> 24 == 0 ? $"{c & 0xFF:X2}{c >> 8 & 0xFF:X2}{c >> 16 & 0xFF:X2}" : null; // scheme colours are skipped

    private byte[]? Picture(int index)
    {
        if (index < 1 || index > _store.Count || _store[index - 1] is not { Offset: >= 0, Length: > 8 } e || e.Offset + e.Length > _pictures.Length) return null;
        // The bitmap follows one or two 16-byte ids and a marker byte: look for its own signature instead.
        var data = _pictures.AsSpan(e.Offset, e.Length);
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47], jpg = [0xFF, 0xD8, 0xFF];
        var at = data[..Math.Min(80, data.Length)].IndexOf(png);
        if (at < 0) at = data[..Math.Min(80, data.Length)].IndexOf(jpg);
        return at < 0 ? null : data[at..].ToArray();
    }

    // ---- output ---------------------------------------------------------------------------------------------------

    private void Write(string destination)
    {
        var slides = ReadSlides();
        if (slides.Count == 0) throw new DocuMindException("Sunuda slayt bulunamadı.");
        using (var template = typeof(PptReader).Assembly.GetManifestResourceStream("DocuMind.Core.Slides.blank.pptx")!)
        using (var o = File.Create(destination)) template.CopyTo(o);

        using var doc = PresentationDocument.Open(destination, true);
        var main = doc.PresentationPart!;
        main.Presentation!.SlideSize = new SlideSize { Cx = (int)(_width * EmuPerUnit), Cy = (int)(_height * EmuPerUnit) };
        var layout = main.SlideMasterParts.First().SlideLayoutParts.First();
        var list = main.Presentation.SlideIdList ??= new SlideIdList();
        uint id = 256;
        foreach (var items in slides)
        {
            var part = main.AddNewPart<SlidePart>();
            part.AddPart(layout);
            var tree = new ShapeTree(new NonVisualGroupShapeProperties(new NonVisualDrawingProperties { Id = 1, Name = "" }, new NonVisualGroupShapeDrawingProperties(), new ApplicationNonVisualDrawingProperties()),
                new GroupShapeProperties(new A.TransformGroup()));
            uint shape = 2;
            foreach (var i in items)
            {
                if (i.Picture > 0 && Picture(i.Picture) is { } image) tree.AppendChild(MakePicture(part, image, i, shape++));
                else if (i.Text.Trim().Length > 0 || i.Fill is not null || i.Line is not null) tree.AppendChild(MakeShape(i, shape++));
            }
            part.Slide = new Slide(new CommonSlideData(tree), new ColorMapOverride(new A.MasterColorMapping()));
            part.Slide.Save();
            list.AppendChild(new SlideId { Id = id++, RelationshipId = main.GetIdOfPart(part) });
        }
        main.Presentation.Save();
    }

    private static A.Transform2D Place(Rect r) => new(new A.Offset { X = (long)(r.X * EmuPerUnit), Y = (long)(r.Y * EmuPerUnit) },
        new A.Extents { Cx = (long)Math.Max(1, r.W * EmuPerUnit), Cy = (long)Math.Max(1, r.H * EmuPerUnit) });

    private static Shape MakeShape(Item i, uint id)
    {
        var props = new ShapeProperties(Place(i.Box), new A.PresetGeometry(new A.AdjustValueList()) { Preset = i.Ellipse ? A.ShapeTypeValues.Ellipse : A.ShapeTypeValues.Rectangle });
        props.AppendChild(i.Fill is { } f ? new A.SolidFill(new A.RgbColorModelHex { Val = f }) : (OpenXmlElement)new A.NoFill());
        props.AppendChild(i.Line is { } l && (i.Fill is not null || i.Text.Length == 0) ? new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = l })) : new A.Outline(new A.NoFill()));
        var dark = i.Fill is { } bg && SKColor.Parse(bg) is var c && c.Red * 0.3 + c.Green * 0.59 + c.Blue * 0.11 < 128;
        var body = new TextBody(new A.BodyProperties(new A.NormalAutoFit()) { Wrap = A.TextWrappingValues.Square, Anchor = i.Title || i.Fill is not null ? A.TextAnchoringTypeValues.Center : A.TextAnchoringTypeValues.Top }, new A.ListStyle());
        foreach (var line in i.Text.Split('\n'))
        {
            var p = new A.Paragraph();
            if (i.Title || i.Fill is not null) p.ParagraphProperties = new A.ParagraphProperties { Alignment = A.TextAlignmentTypeValues.Center };
            var parts = line.Split('\v');
            for (var k = 0; k < parts.Length; k++)
            {
                if (k > 0) p.AppendChild(new A.Break());
                if (parts[k].Length == 0) continue;
                var rp = new A.RunProperties { Language = "tr-TR", FontSize = i.Title ? 3200 : i.Body ? 2200 : 1800, Bold = i.Title };
                if (dark) rp.AppendChild(new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" }));
                p.AppendChild(new A.Run(rp, new A.Text(new string(parts[k].Where(System.Xml.XmlConvert.IsXmlChar).ToArray()))));
            }
            body.AppendChild(p);
        }
        return new Shape(new NonVisualShapeProperties(new NonVisualDrawingProperties { Id = id, Name = (i.Title ? "Başlık " : "Metin ") + id }, new NonVisualShapeDrawingProperties(), new ApplicationNonVisualDrawingProperties()), props, body);
    }

    private static Picture MakePicture(SlidePart part, byte[] data, Item i, uint id)
    {
        var image = part.AddImagePart(data[0] == 0xFF ? ImagePartType.Jpeg : ImagePartType.Png);
        using (var s = new MemoryStream(data)) image.FeedData(s);
        return new Picture(
            new NonVisualPictureProperties(new NonVisualDrawingProperties { Id = id, Name = "Görsel " + id }, new NonVisualPictureDrawingProperties(), new ApplicationNonVisualDrawingProperties()),
            new BlipFill(new A.Blip { Embed = part.GetIdOfPart(image) }, new A.Stretch(new A.FillRectangle())),
            new ShapeProperties(Place(i.Box), new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));
    }
}
