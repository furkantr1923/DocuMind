using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using DocuMind.Core.Common;

namespace DocuMind.Core.Pdf;

public readonly record struct PageSize(double Width, double Height);

/// <summary>Rectangle in points; origin is the top-left corner of the page as displayed (rotation applied).</summary>
public readonly record struct ViewRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

public readonly record struct PdfChar(char Value, ViewRect Box);

public sealed record RenderedPage(byte[] Bgra, int Width, int Height)
{
    public int Stride => Width * 4;
}

public sealed record PdfSearchHit(int Page, int Start, int Length);

public enum PdfAnnotationKind { Highlight, Note, Other }
public sealed record PdfAnnotationInfo(int Page, int Index, PdfAnnotationKind Kind, string Text, ViewRect Bounds);

[Flags]
public enum PdfRights { None = 0, Print = 1, Modify = 2, Copy = 4, Annotate = 8, Assemble = 16, All = 31 }

/// <summary>A PDF opened for reading. The file is streamed from disk, not loaded into memory as a whole.</summary>
public sealed unsafe class PdfFile : IDisposable
{
    private readonly FileStream _stream;
    private readonly byte[] _buffer = new byte[64 * 1024];
    private GCHandle _self;
    private Pdfium.FileAccess* _access;
    private bool _disposed;

    internal nint Handle { get; private set; }
    public string Path { get; }
    public string? Password { get; }
    public int PageCount { get; }
    public bool IsEncrypted { get; }
    public PdfRights Rights { get; }

    public static PdfFile Open(string path, string? password = null) => new(path, password);

    private PdfFile(string path, string? password)
    {
        Path = path;
        Password = password;
        // Sharing everything lets the user move, replace or delete the original while it is open here.
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        try
        {
            if (_stream.Length == 0) throw new DocuMindException("Dosya boş (0 bayt).");
            _self = GCHandle.Alloc(this);
            _access = (Pdfium.FileAccess*)NativeMemory.AllocZeroed((nuint)sizeof(Pdfium.FileAccess));
            _access->Length = new CULong((nuint)_stream.Length);
            _access->GetBlock = &ReadBlock;
            _access->Param = GCHandle.ToIntPtr(_self);

            lock (Pdfium.Gate)
            {
                Handle = Pdfium.FPDF_LoadCustomDocument(_access, password);
                if (Handle == 0) throw OpenError(Pdfium.FPDF_GetLastError(), password);
                PageCount = Pdfium.FPDF_GetPageCount(Handle);
                IsEncrypted = Pdfium.FPDF_GetSecurityHandlerRevision(Handle) >= 0;
                Rights = ReadRights();
            }
            if (PageCount == 0) throw new DocuMindException("PDF dosyasında sayfa bulunamadı.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static Exception OpenError(uint code, string? password) => code switch
    {
        4 => new PasswordRequiredException(!string.IsNullOrEmpty(password)),
        5 => new DocuMindException("Bu PDF desteklenmeyen bir güvenlik yöntemi kullanıyor."),
        _ => new DocuMindException("PDF açılamadı. Dosya bozuk ya da geçerli bir PDF değil.")
    };

    private PdfRights ReadRights()
    {
        if (!IsEncrypted) return PdfRights.All;
        var p = (uint)Pdfium.FPDF_GetDocPermissions(Handle).Value;
        var r = PdfRights.None;
        if ((p & 4) != 0) r |= PdfRights.Print;
        if ((p & 8) != 0) r |= PdfRights.Modify;
        if ((p & 16) != 0) r |= PdfRights.Copy;
        if ((p & 32) != 0) r |= PdfRights.Annotate;
        if ((p & (8 | 1024)) != 0) r |= PdfRights.Assemble;
        return r;
    }

    /// <summary>True when the document restricts something and was not opened with the owner password.</summary>
    public bool IsRestricted => Rights != PdfRights.All;

    public void Require(PdfRights rights)
    {
        if ((Rights & rights) != rights)
            throw new DocuMindException("Belgenin sahibi bu işlemi kısıtlamış. Sürdürmek için belgeyi sahip (izin) parolasıyla açmanız gerekir.");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ReadBlock(nint param, CULong position, byte* target, CULong size)
    {
        try
        {
            var me = (PdfFile)GCHandle.FromIntPtr(param).Target!;
            me._stream.Position = (long)position.Value;
            var span = new Span<byte>(target, (int)size.Value);
            while (span.Length > 0)
            {
                var n = me._stream.Read(me._buffer, 0, Math.Min(span.Length, me._buffer.Length));
                if (n == 0) return 0;
                me._buffer.AsSpan(0, n).CopyTo(span);
                span = span[n..];
            }
            return 1;
        }
        catch { return 0; } // no exception may cross the native boundary
    }

    public PageSize GetPageSize(int page)
    {
        lock (Pdfium.Gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Pdfium.SizeF s;
            return Pdfium.FPDF_GetPageSizeByIndexF(Handle, page, &s) != 0 && s is { Width: > 0, Height: > 0 }
                ? new PageSize(s.Width, s.Height) : new PageSize(595, 842);
        }
    }

    /// <summary>Renders a page. Output is limited to 40 megapixels to keep memory under control.</summary>
    public RenderedPage Render(int page, double scale, bool annotations = true, bool printing = false)
    {
        lock (Pdfium.Gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var p = LoadPage(page);
            try
            {
                double w = Pdfium.FPDF_GetPageWidthF(p), h = Pdfium.FPDF_GetPageHeightF(p);
                const double maxPixels = 40_000_000;
                if (w * h * scale * scale > maxPixels) scale = Math.Sqrt(maxPixels / (w * h));
                int pw = Math.Max(1, (int)Math.Round(w * scale)), ph = Math.Max(1, (int)Math.Round(h * scale));
                var pixels = GC.AllocateUninitializedArray<byte>(pw * ph * 4);
                fixed (byte* ptr = pixels)
                {
                    var bmp = Pdfium.FPDFBitmap_CreateEx(pw, ph, Pdfium.BitmapBgra, ptr, pw * 4);
                    if (bmp == 0) throw new DocuMindException("Sayfa görüntülenemedi.");
                    var flags = (annotations ? Pdfium.RenderAnnotations : 0) | (printing ? Pdfium.RenderPrinting : 0);
                    Pdfium.FPDFBitmap_FillRect(bmp, 0, 0, pw, ph, new CULong(0xFFFFFFFF));
                    Pdfium.FPDF_RenderPageBitmap(bmp, p, 0, 0, pw, ph, 0, flags);
                    Pdfium.FPDFBitmap_Destroy(bmp);
                }
                return new RenderedPage(pixels, pw, ph);
            }
            finally { Pdfium.FPDF_ClosePage(p); }
        }
    }

    /// <summary>Characters in reading order with their boxes in view coordinates.</summary>
    public PdfChar[] GetChars(int page)
    {
        lock (Pdfium.Gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var p = LoadPage(page);
            var text = Pdfium.FPDFText_LoadPage(p);
            try
            {
                var n = Math.Max(0, Pdfium.FPDFText_CountChars(text));
                var map = PageSpace.For(p);
                var chars = new PdfChar[n];
                for (var i = 0; i < n; i++)
                {
                    Pdfium.RectF r; // the loose box spans the whole line height, which suits selection
                    var box = Pdfium.FPDFText_GetLooseCharBox(text, i, &r) != 0 ? map.ToView(r.Left, Math.Min(r.Bottom, r.Top), r.Right, Math.Max(r.Bottom, r.Top)) : default;
                    var u = Pdfium.FPDFText_GetUnicode(text, i);
                    chars[i] = new PdfChar(u is 0 or 0xFFFE or 0xFFFF ? ' ' : u > 0xFFFF ? '\uFFFD' : (char)u, box);
                }
                return JoinSplitLines(chars);
            }
            finally
            {
                Pdfium.FPDFText_ClosePage(text);
                Pdfium.FPDF_ClosePage(p);
            }
        }
    }

    /// <summary>
    /// On pages with very little text PDFium may guess a vertical layout and put a line break after every letter.
    /// When that happens, breaks between letters that sit on the same line are taken out again.
    /// </summary>
    private static PdfChar[] JoinSplitLines(PdfChar[] chars)
    {
        int breaks = chars.Count(c => c.Value == '\n'), letters = chars.Count(c => !char.IsWhiteSpace(c.Value));
        if (breaks < 4 || breaks < letters * 0.6) return chars;
        var result = new List<PdfChar>(chars.Length);
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i].Value is not ('\r' or '\n')) { result.Add(chars[i]); continue; }
            var next = i;
            while (next < chars.Length && (chars[next].Value is '\r' or '\n')) next++;
            if (result.Count > 0 && next < chars.Length)
            {
                ViewRect a = result[^1].Box, b = chars[next].Box;
                var sameLine = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) > 0.2 * Math.Min(a.Height, b.Height) || Math.Abs(a.Bottom - b.Bottom) < 3;
                if (sameLine && b.X >= a.X)
                {
                    if (b.X - a.Right > 0.1 * Math.Max(a.Height, b.Height) && result[^1].Value != ' ')
                        result.Add(new PdfChar(' ', new ViewRect(a.Right, a.Y, b.X - a.Right, a.Height)));
                    i = next - 1;
                    continue;
                }
            }
            for (; i < next; i++) result.Add(chars[i]);
            i = next - 1;
        }
        return [.. result];
    }

    public string GetText(int page) => TextOf(GetChars(page));

    public static string TextOf(ReadOnlySpan<PdfChar> chars)
    {
        var sb = new StringBuilder(chars.Length);
        foreach (var c in chars)
            if (c.Value is not ('\u0002' or '\uFFFE')) sb.Append(c.Value);
        return sb.ToString();
    }

    /// <summary>Case-insensitive search using Turkish rules (İ/i and I/ı).</summary>
    public IEnumerable<PdfSearchHit> Search(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) yield break;
        var needle = TurkishText.Fold(query.Trim());
        for (var page = 0; page < PageCount; page++)
        {
            ct.ThrowIfCancellationRequested();
            var hay = TurkishText.Fold(new string(Array.ConvertAll(GetChars(page), c => c.Value is '\r' or '\n' ? ' ' : c.Value)));
            for (var at = hay.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = hay.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
                yield return new PdfSearchHit(page, at, needle.Length);
        }
    }

    /// <summary>Merges the boxes of neighbouring characters into one rectangle per line.</summary>
    public static List<ViewRect> LineRects(ReadOnlySpan<PdfChar> chars)
    {
        var result = new List<ViewRect>();
        foreach (var c in chars)
        {
            var b = c.Box;
            if (b.Width <= 0 || b.Height <= 0) continue;
            if (result.Count > 0)
            {
                var last = result[^1];
                var overlap = Math.Min(last.Bottom, b.Bottom) - Math.Max(last.Y, b.Y);
                if (overlap > 0.4 * Math.Min(last.Height, b.Height) && b.X < last.Right + 4 * b.Height && b.X > last.X - 2)
                {
                    double x = Math.Min(last.X, b.X), y = Math.Min(last.Y, b.Y);
                    result[^1] = new ViewRect(x, y, Math.Max(last.Right, b.Right) - x, Math.Max(last.Bottom, b.Bottom) - y);
                    continue;
                }
            }
            result.Add(b);
        }
        return result;
    }

    public List<PdfAnnotationInfo> GetAnnotations()
    {
        var list = new List<PdfAnnotationInfo>();
        for (var page = 0; page < PageCount; page++)
            lock (Pdfium.Gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var p = LoadPage(page);
                var map = PageSpace.For(p);
                for (int i = 0, n = Pdfium.FPDFPage_GetAnnotCount(p); i < n; i++)
                {
                    var a = Pdfium.FPDFPage_GetAnnot(p, i);
                    if (a == 0) continue;
                    var type = Pdfium.FPDFAnnot_GetSubtype(a);
                    var kind = type switch
                    {
                        Pdfium.AnnotHighlight => PdfAnnotationKind.Highlight,
                        Pdfium.AnnotText => PdfAnnotationKind.Note,
                        _ => PdfAnnotationKind.Other
                    };
                    if (kind != PdfAnnotationKind.Other)
                    {
                        Pdfium.RectF r;
                        Pdfium.FPDFAnnot_GetRect(a, &r);
                        list.Add(new PdfAnnotationInfo(page, i, kind, AnnotString(a, "Contents"),
                            map.ToView(r.Left, Math.Min(r.Bottom, r.Top), r.Right, Math.Max(r.Bottom, r.Top))));
                    }
                    Pdfium.FPDFPage_CloseAnnot(a);
                }
                Pdfium.FPDF_ClosePage(p);
            }
        return list;
    }

    private static string AnnotString(nint annot, string key)
    {
        var bytes = (int)Pdfium.FPDFAnnot_GetStringValue(annot, key, null, new CULong(0)).Value;
        if (bytes <= 2) return "";
        var buffer = new char[bytes / 2];
        fixed (char* b = buffer) Pdfium.FPDFAnnot_GetStringValue(annot, key, b, new CULong((nuint)bytes));
        return new string(buffer).TrimEnd('\0');
    }

    private nint LoadPage(int index)
    {
        var p = Pdfium.FPDF_LoadPage(Handle, index);
        return p != 0 ? p : throw new DocuMindException($"{index + 1}. sayfa okunamadı; sayfa bozuk olabilir.");
    }

    public void Dispose()
    {
        lock (Pdfium.Gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (Handle != 0) Pdfium.FPDF_CloseDocument(Handle);
            Handle = 0;
            if (_access != null) NativeMemory.Free(_access);
            _access = null;
            if (_self.IsAllocated) _self.Free();
            _stream.Dispose();
        }
    }
}

/// <summary>Maps between PDF page space (bottom-left origin, unrotated) and view space (top-left origin, rotated).</summary>
internal readonly record struct PageSpace(double Left, double Bottom, double Width, double Height, int Rotation)
{
    public static unsafe PageSpace For(nint page)
    {
        Pdfium.RectF r;
        Pdfium.FPDF_GetPageBoundingBox(page, &r);
        return new PageSpace(r.Left, Math.Min(r.Bottom, r.Top), Math.Abs(r.Right - r.Left), Math.Abs(r.Top - r.Bottom),
            Pdfium.FPDFPage_GetRotation(page) & 3);
    }

    public (double X, double Y) ToView(double x, double y)
    {
        x -= Left;
        y -= Bottom;
        return Rotation switch
        {
            1 => (y, x),
            2 => (Width - x, y),
            3 => (Height - y, Width - x),
            _ => (x, Height - y)
        };
    }

    public ViewRect ToView(double l, double b, double r, double t)
    {
        var (x1, y1) = ToView(l, b);
        var (x2, y2) = ToView(r, t);
        return new ViewRect(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));
    }

    public (double X, double Y) ToPage(double vx, double vy)
    {
        var (x, y) = Rotation switch
        {
            1 => (vy, vx),
            2 => (Width - vx, vy),
            3 => (Width - vy, Height - vx),
            _ => (vx, Height - vy)
        };
        return (x + Left, y + Bottom);
    }

    /// <summary>Matrix that places a (w × h) upright form at the given view rectangle, whatever the page rotation.</summary>
    public Pdfium.Matrix Place(ViewRect target, double formWidth, double formHeight, double degrees = 0)
    {
        // Unit vectors of the form's x and y axes, expressed in view space, then in page space.
        double sx = target.Width / formWidth, sy = target.Height / formHeight;
        var a = degrees * Math.PI / 180;
        double cx = target.X + target.Width / 2, cy = target.Y + target.Height / 2;
        (double X, double Y) View(double fx, double fy)
        {
            double dx = (fx - formWidth / 2) * sx, dy = (fy - formHeight / 2) * sy; // y up in form space
            double rx = dx * Math.Cos(a) - dy * Math.Sin(a), ry = dx * Math.Sin(a) + dy * Math.Cos(a);
            return (cx + rx, cy - ry);
        }
        var o = ToPage(View(0, 0).X, View(0, 0).Y);
        var ux = ToPage(View(1, 0).X, View(1, 0).Y);
        var uy = ToPage(View(0, 1).X, View(0, 1).Y);
        return new Pdfium.Matrix
        {
            A = (float)(ux.X - o.X), B = (float)(ux.Y - o.Y),
            C = (float)(uy.X - o.X), D = (float)(uy.Y - o.Y),
            E = (float)o.X, F = (float)o.Y
        };
    }
}
