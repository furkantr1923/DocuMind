using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Documents;
using DocuMind.Core.Ocr;
using DocuMind.Core.Pdf;

namespace DocuMind.App.Pages;

public sealed class OcrPage : PageBase
{
    private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 420, FontSize = 14, Tag = "Tanınan metin burada görünecek. Kaydetmeden önce düzeltebilirsiniz." };
    private readonly TextBlock _file = Body("Dosya seçilmedi."), _info = Small("");
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, MaxHeight = 260 };
    private readonly ComboBox _language = new();
    private readonly TextBox _pages = new() { Tag = "Tümü (ya da örneğin 1-3, 5)" };
    private readonly StackPanel _pageField;
    private readonly Button _run, _copy, _save, _word;
    private readonly List<string> _codes = [];
    private string? _path, _password;
    private int _pageCount;

    internal string Result => _text.Text;

    public OcrPage()
    {
        _run = Btn("Metni tanı", () => _ = RunAsync(), "Primary", "Ocr");
        _copy = Btn("Kopyala", () => Ui.CopyText(_text.Text), icon: "Copy");
        _save = Btn("TXT olarak kaydet", () => Save(".txt"), icon: "Save");
        _word = Btn("Word olarak kaydet", () => Save(".docx"), icon: "Word");
        _pageField = Field("Sayfalar", _pages, "Uzun belgelerde yalnızca gereken sayfaları yazmak zaman kazandırır.");
        _pageField.Visibility = Visibility.Collapsed;
        _text.TextChanged += (_, _) => UpdateButtons();
        var left = Card(Stack(H2("Kaynak"), _file, Gap(new Border { Child = _preview, CornerRadius = new CornerRadius(8), ClipToBounds = true }, top: 10, bottom: 12), Btn("Görsel ya da PDF seç", () => { if (Ui.PickFiles("OCR için dosya seçin", "Görsel ve PDF|*.png;*.jpg;*.jpeg;*.webp;*.pdf", false) is [var f]) Use(f); }, icon: "FolderOpen"),
            Gap(Field("Belge dili", _language, "Türkçe ve İngilizce DocuMind ile birlikte gelir. Başka bir dil için Ayarlar → OCR bölümüne bakın."), top: 18, bottom: 16), _pageField, _run));
        var right = Card(Stack(H2("Metin"), _text, _info, Gap(Row(_copy, Gap(_save, 8), Gap(_word, 8)), top: 12)));
        Content = Scroll(Stack(Header("OCR – metin tanıma", "PNG, JPG, WEBP görsellerindeki ve taranmış PDF sayfalarındaki yazıyı metne dönüştürür. Tanıma bu bilgisayarda yapılır; internet ve ücret gerektirmez."), Columns(16, (left, Star()), (right, Star(1.7)))));
        UpdateButtons();
    }

    public override void Entered()
    {
        var selected = Hub.Store.OcrLanguage;
        _codes.Clear();
        var names = new List<string>();
        var languages = OcrEngine.Languages();
        if (languages.Any(l => l.Code == "tur") && languages.Any(l => l.Code == "eng")) { _codes.Add("tur+eng"); names.Add("Türkçe + İngilizce"); }
        foreach (var l in languages) { _codes.Add(l.Code); names.Add(l.Name); }
        _language.ItemsSource = names;
        _language.SelectedIndex = Math.Max(0, _codes.IndexOf(selected));
        _language.SelectionChanged -= Remember;
        _language.SelectionChanged += Remember;
        UpdateButtons();
    }

    private void Remember(object sender, SelectionChangedEventArgs e) { if (_language.SelectedIndex >= 0) Hub.Store.OcrLanguage = _codes[_language.SelectedIndex]; }

    public override bool AcceptFiles(IReadOnlyList<string> files)
    {
        if (files.FirstOrDefault(f => FileFormats.CategoryOf(f) is FileCategory.Image or FileCategory.Pdf) is not { } file) return false;
        Use(file);
        return true;
    }

    public async void Use(string path)
    {
        try
        {
            byte[]? pixels = null;
            int w = 0, h = 0, pages = 1;
            string? password = null;
            while (true)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (FileFormats.CategoryOf(path) == FileCategory.Pdf)
                        {
                            using var pdf = PdfFile.Open(path, password);
                            pages = pdf.PageCount;
                            var r = pdf.Render(0, 700 / pdf.GetPageSize(0).Width);
                            (pixels, w, h) = (r.Bgra, r.Width, r.Height);
                        }
                        else
                        {
                            using var full = Images.Load(path);
                            var k = Math.Min(1.0, 900.0 / Math.Max(full.Width, full.Height));
                            using var small = full.Resize(new SkiaSharp.SKImageInfo(Math.Max(1, (int)(full.Width * k)), Math.Max(1, (int)(full.Height * k)), SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul), new SkiaSharp.SKSamplingOptions(SkiaSharp.SKFilterMode.Linear, SkiaSharp.SKMipmapMode.Linear));
                            (pixels, w, h) = (small.GetPixelSpan().ToArray(), small.Width, small.Height);
                        }
                    });
                    break;
                }
                catch (PasswordRequiredException e) { if ((password = Ask.Password(Path.GetFileName(path), e.WrongPassword)) is null) return; }
            }
            (_path, _password, _pageCount) = (path, password, pages);
            _file.Text = Path.GetFileName(path) + (pages > 1 ? $" · {pages} sayfa" : "");
            _preview.Source = Ui.Bitmap(pixels!, w, h);
            _pageField.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
            _pages.Clear();
            UpdateButtons();
        }
        catch (Exception e) { Ui.Error(e, "OCR dosyası açılamadı"); }
    }

    internal async Task RunAsync()
    {
        if (_path is null) return;
        List<int>? pages = null;
        if (_pages.Text.Trim().Length > 0 && !Ui.Try("OCR", () => pages = PdfTools.ParseRanges(_pages.Text, _pageCount).SelectMany(g => g).Distinct().ToList())) return;
        var (path, language, password) = (_path, _codes[Math.Max(0, _language.SelectedIndex)], _password);
        OcrResult? result = null;
        if (!await Ui.Run("Metin tanınıyor", (p, ct) => result = OcrEngine.Recognize(path, language, password, pages, p, ct))) return;
        _text.Text = result!.Text;
        _info.Text = result.Text.Length == 0 ? "" : $"Tahminî doğruluk: %{result.Confidence}. " + (result.Confidence < 70 ? "Sonuç hatalı olabilir; daha net ya da yüksek çözünürlüklü bir tarama deneyin." : "Sayı ve özel adları kontrol etmenizi öneririz.");
        if (result.Text.Length == 0) Ui.Info("Metin bulunamadı. Görsel bulanık ya da yazısız olabilir.");
        else Ui.Success("Metin tanındı.");
    }

    private void Save(string extension)
    {
        var name = Path.GetFileNameWithoutExtension(_path ?? "ocr") + " - metin" + extension;
        if (Ui.PickSave("Metni kaydet", Path.Combine(Ui.OutputFolder(), name), extension == ".txt" ? "Metin dosyası (*.txt)|*.txt" : "Word belgesi (*.docx)|*.docx") is not { } target) return;
        if (Ui.Try("Metin kaydedilemedi", () => { if (extension == ".txt") TextFiles.Write(target, _text.Text); else DocxWriter.CreateNew(Importers.FromPlainText(_text.Text), target); })) Ui.Saved("Metin kaydedildi.", target);
    }

    private void UpdateButtons()
    {
        _run.IsEnabled = _path is not null && _codes.Count > 0;
        _copy.IsEnabled = _save.IsEnabled = _word.IsEnabled = _text.Text.Length > 0;
    }
}
