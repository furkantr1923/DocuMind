using System.Xml.Linq;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using SkiaSharp;
using A = DocumentFormat.OpenXml.Drawing;

namespace DocuMind.Core.Slides;

/// <summary>An editable text box on a slide. Paragraphs are separated by '\n'.</summary>
public sealed record SlideText(uint ShapeId, string Name, string Text);

/// <summary>
/// A PPTX opened as a private working copy. Text, slide order and deletions are edited in place, so animations,
/// transitions, media and charts of the remaining slides survive.
/// </summary>
public sealed class SlideDeck : IDisposable
{
    private readonly string _work;
    private readonly PresentationDocument _doc;
    private readonly PresentationPart _part;
    private readonly Lock _gate = new();
    private readonly Dictionary<OpenXmlPart, XElement> _xml = [];
    private readonly Dictionary<string, SKImage?> _images = [];
    private bool _disposed;

    public string Path { get; }
    public double Width { get; }
    public double Height { get; }
    public bool IsModified { get; private set; }

    public static SlideDeck Open(string path)
    {
        var work = TempFiles.NewFile(".pptx");
        try
        {
            using (var i = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                using var o = File.Create(work);
                i.CopyTo(o);
            }
            return new SlideDeck(path, work);
        }
        catch (Exception e) when (e is OpenXmlPackageException or FileFormatException or InvalidDataException or System.Xml.XmlException)
        {
            DocuMindException error;
            using (var s = File.OpenRead(work)) error = DocxReader.Unreadable(s, "PowerPoint", e);
            TempFiles.TryDelete(work);
            throw error;
        }
    }

    private SlideDeck(string path, string work)
    {
        Path = path;
        _work = work;
        _doc = PresentationDocument.Open(work, true, new OpenSettings { AutoSave = false });
        _part = _doc.PresentationPart ?? throw new DocuMindException("Sunu dosyasının içeriği okunamadı.");
        var size = _part.Presentation?.SlideSize;
        Width = (size?.Cx?.Value ?? 12192000) / 12700.0;
        Height = (size?.Cy?.Value ?? 6858000) / 12700.0;
        if (SlideCount == 0)
        {
            Dispose();
            throw new DocuMindException("Sunuda slayt yok.");
        }
    }

    private List<SlideId> Ids => _part.Presentation?.SlideIdList?.Elements<SlideId>().Where(s => s.RelationshipId is not null).ToList() ?? [];
    public int SlideCount { get { lock (_gate) return Ids.Count; } }

    private SlidePart Slide(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var ids = Ids;
        if (index < 0 || index >= ids.Count) throw new DocuMindException($"Sunuda {index + 1}. slayt yok.");
        return (SlidePart)_part.GetPartById(ids[index].RelationshipId!.Value!);
    }

    // ---- text -----------------------------------------------------------------------------------------------------

    public List<SlideText> GetTexts(int index)
    {
        lock (_gate)
            return Slide(index).Slide!.Descendants<Shape>().Where(s => s.TextBody is not null)
                .Select(s => new SlideText(IdOf(s), NameOf(s), TextOf(s.TextBody!))).ToList();
    }

    public string GetNotes(int index)
    {
        lock (_gate)
        {
            var body = Slide(index).NotesSlidePart?.NotesSlide?.Descendants<Shape>()
                .FirstOrDefault(s => s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type?.Value == PlaceholderValues.Body);
            return body?.TextBody is { } t ? TextOf(t).Trim() : "";
        }
    }

    private static uint IdOf(Shape s) => s.NonVisualShapeProperties?.NonVisualDrawingProperties?.Id?.Value ?? 0;

    private static string NameOf(Shape s)
    {
        var type = s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type;
        if (type is not null)
        {
            if (type.Value == PlaceholderValues.Title || type.Value == PlaceholderValues.CenteredTitle) return "Başlık";
            if (type.Value == PlaceholderValues.SubTitle) return "Alt başlık";
            if (type.Value == PlaceholderValues.Footer) return "Alt bilgi";
            if (type.Value == PlaceholderValues.SlideNumber) return "Slayt numarası";
            if (type.Value == PlaceholderValues.DateAndTime) return "Tarih";
        }
        return s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape is not null ? "İçerik" : "Metin kutusu";
    }

    private static string TextOf(TextBody body) => string.Join('\n', body.Elements<A.Paragraph>().Select(p =>
        string.Concat(p.ChildElements.Select(e => e switch
        {
            A.Run r => r.Text?.Text ?? "",
            A.Field f => f.Text?.Text ?? "",
            A.Break => "\v",
            _ => ""
        }))));

    /// <summary>
    /// Replaces the text of a shape. Each paragraph keeps the formatting of its first run; paragraphs whose text did not
    /// change are left as they are, including mixed formatting.
    /// </summary>
    public void SetText(int index, uint shapeId, string text)
    {
        lock (_gate)
        {
            var part = Slide(index);
            var body = part.Slide!.Descendants<Shape>().FirstOrDefault(s => IdOf(s) == shapeId && s.TextBody is not null)?.TextBody
                ?? throw new DocuMindException("Metin kutusu bulunamadı.");
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            var old = TextOf(body).Split('\n');
            if (lines.SequenceEqual(old)) return;
            var paragraphs = body.Elements<A.Paragraph>().ToList();
            for (var i = 0; i < lines.Length; i++)
            {
                if (i < paragraphs.Count)
                {
                    if (i < old.Length && old[i] == lines[i]) continue;
                    Fill(paragraphs[i], lines[i]);
                }
                else
                {
                    var model = paragraphs[^1];
                    var added = (A.Paragraph)model.CloneNode(true);
                    Fill(added, lines[i]);
                    paragraphs[^1].InsertAfterSelf(added);
                    paragraphs.Add(added);
                }
            }
            for (var i = lines.Length; i < paragraphs.Count; i++) paragraphs[i].Remove();
            part.Slide.Save();
            _xml.Remove(part);
            IsModified = true;
        }
    }

    private static void Fill(A.Paragraph p, string text)
    {
        var format = p.Descendants<A.RunProperties>().FirstOrDefault()?.CloneNode(true) as A.RunProperties;
        if (format is null && p.GetFirstChild<A.EndParagraphRunProperties>() is { } end)
        {
            format = new A.RunProperties();
            foreach (var a in end.GetAttributes()) format.SetAttribute(a);
            foreach (var c in end.ChildElements) format.AppendChild(c.CloneNode(true));
        }
        foreach (var e in p.ChildElements.Where(e => e is A.Run or A.Field or A.Break).ToList()) e.Remove();
        var tail = p.GetFirstChild<A.EndParagraphRunProperties>();
        var parts = text.Split('\v');
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0) Add(new A.Break());
            if (parts[i].Length == 0) continue;
            var run = new A.Run { Text = new A.Text(parts[i]) };
            if (format is not null) run.RunProperties = (A.RunProperties)format.CloneNode(true);
            Add(run);
        }
        void Add(OpenXmlElement e) { if (tail is not null) tail.InsertBeforeSelf(e); else p.AppendChild(e); }
    }

    // ---- structure ------------------------------------------------------------------------------------------------

    public void Delete(int index)
    {
        lock (_gate)
        {
            var ids = Ids;
            if (ids.Count <= 1) throw new DocuMindException("Sunuda en az bir slayt kalmalı.");
            var part = Slide(index);
            var rel = ids[index].RelationshipId!.Value!;
            var numeric = ids[index].Id!.Value;
            ids[index].Remove();
            // Sections and custom shows refer to slides too; a dangling id makes PowerPoint ask for a repair.
            foreach (var e in _part.Presentation!.Descendants().Where(e => e.LocalName == "sldId" && e.Parent is not SlideIdList
                         && e.GetAttributes().Any(a => a.LocalName == "id" && a.Value == numeric.ToString())).ToList()) e.Remove();
            foreach (var e in _part.Presentation.Descendants<SlideListEntry>().Where(e => e.Id?.Value == rel).ToList()) e.Remove();
            _part.DeletePart(part);
            _part.Presentation.Save();
            _xml.Remove(part);
            IsModified = true;
        }
    }

    public void Move(int from, int to)
    {
        lock (_gate)
        {
            var ids = Ids;
            if (from == to || from < 0 || to < 0 || from >= ids.Count || to >= ids.Count) return;
            var moving = ids[from];
            moving.Remove();
            ids.RemoveAt(from);
            if (to == 0) ids[0].InsertBeforeSelf(moving);
            else ids[to - 1].InsertAfterSelf(moving);
            _part.Presentation!.Save();
            IsModified = true;
        }
    }

    // ---- output ---------------------------------------------------------------------------------------------------

    public void Save(string destination)
    {
        if (!System.IO.Path.GetExtension(destination).Equals(".pptx", StringComparison.OrdinalIgnoreCase))
            throw new DocuMindException("Sunular PPTX olarak kaydedilir.");
        lock (_gate)
        {
            _doc.Save();
            SafePaths.WriteAtomically(destination, t => { using var clone = _doc.Clone(t); });
            IsModified = false;
        }
    }

    public RenderedSlide Render(int index, int pixelWidth)
    {
        lock (_gate)
        {
            var scale = pixelWidth / Width;
            var info = new SKImageInfo(pixelWidth, Math.Max(1, (int)Math.Round(Height * scale)), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info) ?? throw new DocuMindException("Slayt görüntülenemedi.");
            surface.Canvas.Scale((float)scale);
            Draw(index, surface.Canvas);
            var pixels = new byte[info.BytesSize];
            unsafe { fixed (byte* p = pixels) surface.ReadPixels(info, (nint)p, info.RowBytes, 0, 0); }
            return new RenderedSlide(pixels, info.Width, info.Height);
        }
    }

    public void ExportPdf(string destination, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        SafePaths.WriteAtomically(destination, temp => { Draft(temp); Pdf.FontSubsetter.Shrink(temp); });

        void Draft(string temp)
        {
            using var stream = new SKFileWStream(temp);
            using var pdf = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Creator = "DocuMind", Producer = "DocuMind", RasterDpi = 200, EncodingQuality = 88, Creation = DateTime.Now })
                ?? throw new DocuMindException("PDF oluşturulamadı.");
            for (int i = 0, n = SlideCount; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                lock (_gate) Draw(i, pdf.BeginPage((float)Width, (float)Height));
                pdf.EndPage();
                progress?.Report((i + 1.0) / n);
            }
            pdf.Close();
        }
    }

    public string ToPlainText()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0, n = SlideCount; i < n; i++)
        {
            sb.AppendLine($"## Slayt {i + 1}");
            lock (_gate)
                foreach (var body in Slide(i).Slide!.Descendants().Where(e => e is TextBody or A.TextBody))
                {
                    var t = string.Join('\n', body.Elements<A.Paragraph>().Select(p => string.Concat(p.Descendants<A.Text>().Select(x => x.Text)))).Trim();
                    if (t.Length > 0) sb.AppendLine(t);
                }
            if (GetNotes(i) is { Length: > 0 } notes) sb.AppendLine("Konuşmacı notu: " + notes);
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    private void Draw(int index, SKCanvas canvas)
    {
        var slide = Slide(index);
        var layout = slide.SlideLayoutPart;
        var master = layout?.SlideMasterPart;
        new SlideRenderer(canvas, new SlideContext
        {
            Slide = Xml(slide)!, Layout = Xml(layout), Master = Xml(master), Theme = Xml(master?.ThemePart), Presentation = Xml(_part),
            Width = Width, Height = Height, Number = index + 1,
            Image = (level, id) => Image(level switch { 0 => slide, 1 => layout, _ => (OpenXmlPart?)master }, id)
        }).Draw();
    }

    private XElement? Xml(OpenXmlPart? part)
    {
        if (part is null) return null;
        if (_xml.TryGetValue(part, out var x)) return x;
        using var s = part.GetStream(FileMode.Open, FileAccess.Read);
        return _xml[part] = XElement.Load(s);
    }

    private SKImage? Image(OpenXmlPart? owner, string id)
    {
        try
        {
            if (owner?.GetPartById(id) is not ImagePart part) return null;
            var key = part.Uri.ToString();
            if (_images.TryGetValue(key, out var image)) return image;
            using var s = part.GetStream(FileMode.Open, FileAccess.Read);
            using var data = SKData.Create(s);
            return _images[key] = data is null ? null : SKImage.FromEncodedData(data); // EMF/WMF/SVG yield null
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var i in _images.Values) i?.Dispose();
            _images.Clear();
            _xml.Clear();
            _doc.Dispose();
        }
        TempFiles.TryDelete(_work);
    }
}

public sealed record RenderedSlide(byte[] Bgra, int Width, int Height);
