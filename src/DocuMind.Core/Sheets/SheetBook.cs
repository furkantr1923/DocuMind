using System.Globalization;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using NPOI.HSSF.UserModel;
using NPOI.HSSF.Util;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;
using TextAlign = DocuMind.Core.Documents.TextAlign;

namespace DocuMind.Core.Sheets;

public sealed record CellLook(bool Bold, bool Italic, bool Underline, string? Color, string? Fill, TextAlign? Align, double FontSize, string Font, bool Wrap);

/// <summary>
/// One interface over XLSX, XLS and CSV. Unknown workbook parts (charts, pictures, pivot tables) stay in the file
/// because NPOI writes back everything it has loaded.
/// </summary>
public sealed class SheetBook : IDisposable
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IWorkbook _book;
    private readonly DataFormatter _formatter = new(Tr);
    private readonly IFormulaEvaluator _evaluator;
    private readonly TextContent? _csv;
    private readonly char _separator;

    public string Path { get; }
    public bool IsCsv => _csv is not null;
    public bool IsModified { get; private set; }

    private SheetBook(string path, IWorkbook book, TextContent? csv = null, char separator = ';')
    {
        Path = path;
        _book = book;
        _csv = csv;
        _separator = separator;
        _evaluator = book.GetCreationHelper().CreateFormulaEvaluator();
        _evaluator.IgnoreMissingWorkbooks = true;
    }

    public static SheetBook Open(string path)
    {
        if (System.IO.Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase)) return OpenCsv(path);
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            Span<byte> sig = stackalloc byte[4];
            if (s.Read(sig) < 4) throw new DocuMindException("Excel dosyası boş ya da bozuk.");
            s.Position = 0;
            // The content decides, not the extension: ".xls" files are often XLSX inside and vice versa.
            var book = sig[0] == 'P' && sig[1] == 'K' ? (IWorkbook)new XSSFWorkbook(s) : new HSSFWorkbook(s);
            if (book.NumberOfSheets == 0) throw new DocuMindException("Çalışma kitabında sayfa yok.");
            return new SheetBook(path, book);
        }
        catch (Exception e) when (e is not (DocuMindException or UnauthorizedAccessException or OutOfMemoryException))
        {
            if (e.GetType().Name.Contains("Encrypted") || e.Message.Contains("EncryptedPackage") || e.Message.Contains("password", StringComparison.OrdinalIgnoreCase))
                throw new DocuMindException("Bu Excel dosyası parola korumalı. Parolayı Excel içinde kaldırıp yeniden deneyin.", e);
            throw new DocuMindException("Excel dosyası bozuk ya da geçerli değil.", e);
        }
    }

    private static SheetBook OpenCsv(string path)
    {
        var text = TextFiles.Read(path);
        var sep = Csv.DetectSeparator(text.Text);
        var rows = Csv.Parse(text.Text, sep);
        var book = new XSSFWorkbook();
        var sheet = book.CreateSheet("CSV");
        for (var r = 0; r < Math.Min(rows.Count, 1_048_576); r++)
        {
            var row = sheet.CreateRow(r);
            for (var c = 0; c < Math.Min(rows[r].Length, 16_384); c++)
                if (rows[r][c].Length > 0) row.CreateCell(c).SetCellValue(rows[r][c]); // kept as text: no silent conversions
        }
        return new SheetBook(path, book, text, sep);
    }

    public static SheetBook CreateNew()
    {
        var b = new XSSFWorkbook();
        b.CreateSheet("Sayfa1");
        return new SheetBook("", b);
    }

    // ---- structure ------------------------------------------------------------------------------------------------

    public IReadOnlyList<string> SheetNames => Enumerable.Range(0, _book.NumberOfSheets).Select(_book.GetSheetName).ToList();
    public bool IsHidden(int sheet) => _book.IsSheetHidden(sheet);
    public int RowCount(int sheet) => _book.GetSheetAt(sheet) is { PhysicalNumberOfRows: > 0 } s ? s.LastRowNum + 1 : 0;

    public int ColumnCount(int sheet)
    {
        var max = 0;
        var s = _book.GetSheetAt(sheet);
        for (var i = 0; i <= s.LastRowNum; i++) max = Math.Max(max, s.GetRow(i)?.LastCellNum ?? 0);
        return max;
    }

    /// <summary>Column width in points.</summary>
    public double ColumnWidth(int sheet, int column) => _book.GetSheetAt(sheet).GetColumnWidth(column) / 256.0 * 5.35 + 3.75;
    public bool ColumnHidden(int sheet, int column) => _book.GetSheetAt(sheet).IsColumnHidden(column);
    public double RowHeight(int sheet, int row)
    {
        var s = _book.GetSheetAt(sheet);
        return s.GetRow(row) is { } r ? r.ZeroHeight ? 0 : r.HeightInPoints : s.DefaultRowHeightInPoints;
    }

    public IReadOnlyList<(int FirstRow, int LastRow, int FirstColumn, int LastColumn)> Merges(int sheet)
        => _book.GetSheetAt(sheet).MergedRegions.Select(m => (m.FirstRow, m.LastRow, m.FirstColumn, m.LastColumn)).ToList();

    // ---- cells ----------------------------------------------------------------------------------------------------

    private ICell? Cell(int sheet, int row, int col) => _book.GetSheetAt(sheet).GetRow(row)?.GetCell(col);

    /// <summary>Formatted value as it would appear in a spreadsheet; formulas show their result.</summary>
    public string Display(int sheet, int row, int col)
    {
        if (Cell(sheet, row, col) is not { } c) return "";
        try { return _formatter.FormatCellValue(c, _evaluator); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Unsupported function or external link: fall back to the value stored by the last application.
            return Cached(c);
        }
    }

    private string Cached(ICell c)
    {
        try
        {
            return c.CachedFormulaResultType switch
            {
                CellType.Numeric => _formatter.FormatRawCellContents(c.NumericCellValue, c.CellStyle.DataFormat, c.CellStyle.GetDataFormatString()),
                CellType.String => c.StringCellValue,
                CellType.Boolean => c.BooleanCellValue ? "DOĞRU" : "YANLIŞ",
                _ => "#HATA"
            };
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { return "#HATA"; }
    }

    /// <summary>What the user edits: the formula with '=', or the raw value.</summary>
    public string Raw(int sheet, int row, int col)
    {
        if (Cell(sheet, row, col) is not { } c) return "";
        return c.CellType switch
        {
            CellType.Formula => "=" + c.CellFormula,
            CellType.Numeric when DateUtil.IsCellDateFormatted(c) => Display(sheet, row, col),
            CellType.Numeric => c.NumericCellValue.ToString("G15", Tr),
            CellType.Boolean => c.BooleanCellValue ? "DOĞRU" : "YANLIŞ",
            CellType.String => c.StringCellValue,
            _ => ""
        };
    }

    /// <summary>Stores a typed value. Numbers follow Turkish rules (1.234,5); '=' starts a formula.</summary>
    public void SetValue(int sheet, int row, int col, string input)
    {
        if (input == Raw(sheet, row, col)) return;
        var s = _book.GetSheetAt(sheet);
        var cell = (s.GetRow(row) ?? s.CreateRow(row)).GetCell(col) ?? s.GetRow(row).CreateCell(col);
        var wasDate = cell.CellType == CellType.Numeric && DateUtil.IsCellDateFormatted(cell);
        if (IsCsv) cell.SetCellValue(input);
        else if (input.Length == 0) cell.SetBlank();
        else if (input.StartsWith('=') && input.Length > 1)
        {
            var old = Raw(sheet, row, col);
            try { cell.SetCellFormula(input[1..]); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                throw new DocuMindException($"Formül anlaşılamadı: {input}\nFormüllerde İngilizce işlev adı ve virgül kullanın. Örnek: =SUM(A1:A5)", e);
            }
            _evaluator.ClearAllCachedResultValues();
            try { _evaluator.EvaluateFormulaCell(cell); }
            catch (Exception e) when (e is not OutOfMemoryException) { Log.Warn($"Formül hesaplanamadı (önceki değer: {old.Length} karakter).", e); }
        }
        else if (wasDate && DateTime.TryParse(input, Tr, out var date)) cell.SetCellValue(date);
        else if (double.TryParse(input, NumberStyles.Float | NumberStyles.AllowThousands, Tr, out var n) && LooksNumeric(input)) cell.SetCellValue(n);
        else if (input is "DOĞRU" or "YANLIŞ") cell.SetCellValue(input == "DOĞRU");
        else cell.SetCellValue(input);
        _evaluator.ClearAllCachedResultValues();
        IsModified = true;
    }

    /// <summary>Leading zeros ("0532…"), and misplaced dots ("12.05") mean text or date, not a number.</summary>
    private static bool LooksNumeric(string s)
    {
        var t = s.Trim().TrimStart('-', '+');
        if (t.Length > 1 && t[0] == '0' && t[1] != ',') return false;
        var dot = t.IndexOf('.');
        if (dot < 0) return true;
        var groups = t.Split(',')[0].Split('.');
        return groups[0].Length is >= 1 and <= 3 && groups.Skip(1).All(g => g.Length == 3);
    }

    public CellLook Look(int sheet, int row, int col)
    {
        var style = Cell(sheet, row, col)?.CellStyle;
        if (style is null) return Default;
        if (_looks.TryGetValue(style.Index, out var known)) return known;
        var font = _book.GetFontAt(style.FontIndex);
        var align = style.Alignment switch
        {
            HorizontalAlignment.Center or HorizontalAlignment.CenterSelection => TextAlign.Center,
            HorizontalAlignment.Right => TextAlign.Right,
            HorizontalAlignment.Justify => TextAlign.Justify,
            HorizontalAlignment.Left => TextAlign.Left,
            _ => (TextAlign?)null
        };
        string? color = font is XSSFFont xf ? Rgb(xf.GetXSSFColor()) : HssfColor(font.Color);
        string? fill = !HasFill(style) ? null
            : style is XSSFCellStyle xs ? Rgb(xs.FillForegroundXSSFColor) : HssfColor(style.FillForegroundColor);
        return _looks[style.Index] = new CellLook(font.IsBold, font.IsItalic, font.Underline != FontUnderlineType.None, color == "#000000" ? null : color,
            fill, align, font.FontHeightInPoints, font.FontName, style.WrapText);
    }

    /// <summary>NPOI throws when an XLSX fill element is present but empty, which some writers produce.</summary>
    private static bool HasFill(ICellStyle style)
    {
        try { return style.FillPattern != FillPattern.NoFill; }
        catch (InvalidOperationException) { return false; }
    }

    private readonly Dictionary<short, CellLook> _looks = [];
    private static readonly CellLook Default = new(false, false, false, null, null, null, 11, "Calibri", false);

    /// <summary>Numbers are right-aligned unless the cell says otherwise.</summary>
    public bool IsNumber(int sheet, int row, int col)
        => Cell(sheet, row, col) is { } c && (c.CellType == CellType.Numeric || c.CellType == CellType.Formula && c.CachedFormulaResultType == CellType.Numeric);

    /// <summary>Numeric value of a cell for which <see cref="IsNumber"/> is true.</summary>
    public double Number(int sheet, int row, int col) => Cell(sheet, row, col)?.NumericCellValue ?? 0;

    private static string? Rgb(XSSFColor? c)
    {
        var rgb = c?.RGBWithTint ?? c?.RGB;
        return rgb is { Length: 3 } ? $"#{rgb[0]:X2}{rgb[1]:X2}{rgb[2]:X2}" : null;
    }

    private string? HssfColor(short index)
    {
        if (index is 0x7FFF or 64 or 65) return null;
        var t = (_book as HSSFWorkbook)?.GetCustomPalette().GetColor(index)?.GetTriplet();
        return t is { Length: 3 } ? $"#{t[0]:X2}{t[1]:X2}{t[2]:X2}" : null;
    }

    public void Format(int sheet, IEnumerable<(int Row, int Col)> cells, bool? bold = null, bool? italic = null, TextAlign? align = null, string? fill = null, bool clearFill = false)
    {
        if (IsCsv) throw new DocuMindException("CSV dosyaları biçim bilgisi saklamaz. Biçimlendirmek için XLSX olarak kaydedin.");
        var s = _book.GetSheetAt(sheet);
        var cache = new Dictionary<short, ICellStyle>();
        foreach (var (r, c) in cells)
        {
            var cell = (s.GetRow(r) ?? s.CreateRow(r)).GetCell(c) ?? s.GetRow(r).CreateCell(c);
            if (!cache.TryGetValue(cell.CellStyle.Index, out var style))
            {
                style = _book.CreateCellStyle();
                style.CloneStyleFrom(cell.CellStyle);
                if (bold is not null || italic is not null)
                {
                    var old = _book.GetFontAt(cell.CellStyle.FontIndex);
                    var f = _book.CreateFont();
                    f.CloneStyleFrom(old);
                    if (bold is { } b) f.IsBold = b;
                    if (italic is { } i) f.IsItalic = i;
                    style.SetFont(f);
                }
                if (align is { } a)
                    style.Alignment = a switch { TextAlign.Center => HorizontalAlignment.Center, TextAlign.Right => HorizontalAlignment.Right, _ => HorizontalAlignment.Left };
                if (clearFill) style.FillPattern = FillPattern.NoFill;
                else if (fill is not null)
                {
                    var rgb = Convert.FromHexString(fill.TrimStart('#'));
                    if (style is XSSFCellStyle xs) xs.SetFillForegroundColor(new XSSFColor { RGB = rgb });
                    else if (_book is HSSFWorkbook h)
                        style.FillForegroundColor = (h.GetCustomPalette().FindColor(rgb[0], rgb[1], rgb[2]) ?? h.GetCustomPalette().FindSimilarColor(rgb[0], rgb[1], rgb[2])).Indexed;
                    style.FillPattern = FillPattern.SolidForeground;
                }
                cache[cell.CellStyle.Index] = style;
                cache[style.Index] = style;
            }
            cell.CellStyle = style;
        }
        _looks.Clear();
        IsModified = true;
    }

    // ---- output ---------------------------------------------------------------------------------------------------

    /// <summary>Extension is dictated by the workbook kind; <see cref="NativeExtension"/> tells which one.</summary>
    public string NativeExtension => IsCsv ? ".csv" : _book is HSSFWorkbook ? ".xls" : ".xlsx";

    public void Save(string destination)
    {
        var ext = System.IO.Path.GetExtension(destination).ToLowerInvariant();
        if (ext == ".csv")
        {
            TextFiles.Write(destination, ToCsv(0, _csv is null ? ';' : _separator), _csv);
            if (IsCsv) IsModified = false;
            return;
        }
        if (IsCsv && ext == ".xlsx") { CsvToWorkbook(destination); return; }
        if (ext != NativeExtension)
            throw new DocuMindException($"Bu çalışma kitabı {NativeExtension} olarak kaydedilebilir.");
        // Let Excel refresh every formula with its own engine when the file is opened there.
        for (var i = 0; IsModified && i < _book.NumberOfSheets; i++) _book.GetSheetAt(i).ForceFormulaRecalculation = true;
        SafePaths.WriteAtomically(destination, t =>
        {
            using var o = new FileStream(t, FileMode.Create, FileAccess.Write);
            _book.Write(o, true);
        });
        IsModified = false;
    }

    public string ToCsv(int sheet, char separator = ';')
    {
        var cols = ColumnCount(sheet);
        return Csv.Format(Enumerable.Range(0, RowCount(sheet)).Select(r =>
            (IReadOnlyList<string>)Enumerable.Range(0, cols).Select(c => Display(sheet, r, c)).ToArray()), separator);
    }

    /// <summary>CSV → XLSX. Only unambiguous numbers become numeric cells; codes such as "00123" stay text.</summary>
    private void CsvToWorkbook(string destination)
    {
        var comma = _separator == ',';
        var book = new XSSFWorkbook();
        var target = book.CreateSheet("Sayfa1");
        var src = _book.GetSheetAt(0);
        var widths = new Dictionary<int, int>();
        for (var r = 0; r <= src.LastRowNum; r++)
        {
            if (src.GetRow(r) is not { } row) continue;
            var o = target.CreateRow(r);
            foreach (var c in row.Cells)
            {
                var v = c.StringCellValue;
                var cell = o.CreateCell(c.ColumnIndex);
                if (ParseCsvNumber(v, comma) is { } n) cell.SetCellValue(n);
                else cell.SetCellValue(v);
                widths[c.ColumnIndex] = Math.Clamp(Math.Max(widths.GetValueOrDefault(c.ColumnIndex), v.Length), 8, 60);
            }
        }
        foreach (var (c, w) in widths) target.SetColumnWidth(c, (w + 2) * 256);
        SafePaths.WriteAtomically(destination, t =>
        {
            using var o = new FileStream(t, FileMode.Create, FileAccess.Write);
            book.Write(o, true);
        });
    }

    /// <summary>In a comma-separated file the decimal mark is '.', otherwise Turkish notation is assumed.</summary>
    internal static double? ParseCsvNumber(string v, bool commaSeparated)
    {
        var t = v.Trim();
        if (t.Length is 0 or > 15) return null;
        var body = t.TrimStart('-');
        var mark = commaSeparated ? '.' : ',';
        if (body.Length == 0 || !char.IsAsciiDigit(body[0]) || !char.IsAsciiDigit(body[^1])) return null;
        if (body.Length > 1 && body[0] == '0' && body[1] != mark) return null;
        if (body.Any(c => !char.IsAsciiDigit(c) && c != mark) || body.Count(c => c == mark) > 1) return null;
        return double.Parse(t.Replace(mark, '.'), CultureInfo.InvariantCulture);
    }

    public string ToPlainText()
    {
        var sb = new System.Text.StringBuilder();
        for (var s = 0; s < _book.NumberOfSheets; s++)
        {
            if (IsHidden(s)) continue;
            if (_book.NumberOfSheets > 1) sb.Append("## ").AppendLine(_book.GetSheetName(s));
            var cols = ColumnCount(s);
            for (int r = 0, rows = RowCount(s); r < rows; r++)
            {
                var line = string.Join('\t', Enumerable.Range(0, cols).Select(c => Display(s, r, c))).TrimEnd('\t');
                if (line.Length > 0) sb.AppendLine(line);
            }
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    public static string ColumnName(int index) => CellReference.ConvertNumToColString(index);

    public void Dispose() => _book.Close();
}
