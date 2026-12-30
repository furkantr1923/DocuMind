using System.IO;
using System.Windows;
using System.Windows.Controls;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.App.Viewers;
using DocuMind.Core.Ai;
using DocuMind.Core.Common;
using DocuMind.Core.Conversion;
using DocuMind.Core.Documents;

namespace DocuMind.App.Pages;

/// <summary>Summaries with a configurable online provider, plus an offline digest that uses no AI.</summary>
public sealed class AiPage : PageBase
{
    private readonly ComboBox _document = new();
    private readonly WrapPanel _kinds = new();
    private readonly ContentControl _result = new() { Focusable = false };
    private readonly StackPanel _status = new();
    private readonly Button _run, _offline, _copy, _save;
    private readonly TextBlock _source = Small("");
    private readonly List<(string Text, Func<Task<string>> Read)> _choices = [];
    private SummaryKind _kind = SummaryKind.Structured;
    private string _markdown = "", _title = "belge";
    private string? _picked;

    internal string Result => _markdown;

    public AiPage()
    {
        foreach (var k in Enum.GetValues<SummaryKind>())
        {
            var b = new RadioButton { Content = Summarizer.KindName(k), Style = Ui.Style("Segment"), IsChecked = k == _kind };
            b.Checked += (_, _) => _kind = k;
            _kinds.Children.Add(b);
        }
        _run = Btn("Yapay zekâ ile özetle", () => _ = RunAsync(), "Primary", "Ai");
        _offline = Btn("Çevrimdışı özet çıkar", () => _ = OfflineAsync(), icon: "Offline");
        _copy = Btn("Kopyala", () => Ui.CopyText(_markdown), icon: "Copy");
        _save = Btn("Kaydet", Save, icon: "Save");
        var pick = Btn("Dosya seç", () => { if (Ui.PickFiles("Özetlenecek belge", Ui.AllFilter, false) is [var f]) AcceptFiles([f]); }, icon: "FolderOpen");
        DockPanel.SetDock(pick, Dock.Right);
        var left = Stack(Card(Stack(H2("Belge"), new DockPanel { Children = { Gap(pick, 8), _document } }, Gap(H2("Ne istiyorsunuz?"), top: 20, bottom: 10), _kinds, Gap(_run, top: 12), Gap(_offline, top: 10),
            Small("Çevrimdışı özet yapay zekâ kullanmaz: belgenin öne çıkan cümlelerini, tarihleri ve tutarları olduğu gibi listeler.", 10))), _status);
        var head = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 8), Children = { H2("Sonuç") } };
        var tools = Row(_copy, Gap(_save, 8));
        DockPanel.SetDock(tools, Dock.Right);
        head.Children.Add(tools);
        var right = Card(Stack(head, _source, Gap(new Border { Child = _result, MinHeight = 420 }, top: 10)));
        Content = Scroll(Stack(Header("Yapay zekâ asistanı", "Belgelerinizi özetleyin; ana konuları, önemli bilgileri, tarihleri ve isimleri çıkarın."), Columns(16, (left, Star()), (right, Star(1.6)))));
        ShowResult("", "");
    }

    public override void Entered()
    {
        var keep = _document.SelectedIndex > 0 ? _document.SelectedItem as string : null;
        _choices.Clear();
        if (_picked is not null) AddFile(_picked);
        foreach (var d in Ui.Main.OpenDocuments.Where(d => d is not (ImageView or ArchiveView))) _choices.Add(("Açık: " + d.Title, d.GetTextAsync));
        foreach (var r in Hub.Store.Recents(12).Select(r => r.Path).Where(p => p != _picked && File.Exists(p) && Readable(p))) AddFile(r);
        _document.ItemsSource = _choices.Select(c => c.Text).ToList();
        _document.SelectedIndex = _choices.Count == 0 ? -1 : Math.Max(0, _choices.FindIndex(c => c.Text == keep));
        _run.IsEnabled = _offline.IsEnabled = _choices.Count > 0;

        void AddFile(string p) => _choices.Add((Path.GetFileName(p), () => Task.Run(() => DocumentText.Extract(p, null, Hub.Engines))));
        ShowProvider();
    }

    private static bool Readable(string p) => FileFormats.Find(p) is { } f && f.Abilities.HasFlag(FormatAbility.ExtractText) && f.Category != FileCategory.Image;

    private void ShowProvider()
    {
        _status.Children.Clear();
        var p = Hub.CurrentProvider;
        var s = Hub.SettingsFor(p);
        var ready = Hub.AiReady;
        var settings = Btn(ready ? "Sağlayıcıyı değiştir" : "Yapay zekâyı ayarla", () => Ui.Main.Navigate<SettingsPage>("settings").ShowAi(), ready ? "ButtonCore" : "Primary", "Settings");
        _status.Children.Add(Card(Stack(
            Row(new Icon { Kind = ready ? "Success" : "Key", Size = 18, Foreground = Ui.Brush(ready ? "Success" : "Accent"), Margin = new Thickness(0, 0, 10, 0) }, new TextBlock { Text = ready ? $"{p.Info.Name} hazır" : "Yapay zekâ henüz ayarlanmadı", Style = Ui.Style("H2"), VerticalAlignment = VerticalAlignment.Center }),
            Gap(Body(ready ? $"Model: {s.Model}. {p.Info.Terms}" : "Özet için ücretsiz bir sağlayıcı hesabı ve API anahtarı gerekir. Anahtarı bir kez girmeniz yeterlidir. Ayarlamadan da çevrimdışı özeti kullanabilirsiniz."), top: 10, bottom: 14), settings)));
    }

    public override bool AcceptFiles(IReadOnlyList<string> files)
    {
        if (files.FirstOrDefault(Readable) is not { } f) { Ui.Info("Bu dosyadan metin çıkarılamıyor. Görseller için önce OCR'ı kullanın."); return true; }
        _picked = f;
        Entered();
        _document.SelectedIndex = 0;
        return true;
    }

    public void UseDocument(DocumentView d)
    {
        Entered();
        _document.SelectedIndex = Math.Max(0, _choices.FindIndex(c => c.Text == "Açık: " + d.Title));
    }

    private async Task<string?> ReadDocument()
    {
        if (_document.SelectedIndex < 0) { Ui.Info("Önce bir belge seçin."); return null; }
        var choice = _choices[_document.SelectedIndex];
        _title = Path.GetFileNameWithoutExtension(choice.Text.Replace("Açık: ", ""));
        string? text = null;
        return await Ui.Run("Belge okunuyor", async (_, _) => text = await choice.Read()) ? text : null;
    }

    internal async Task OfflineAsync()
    {
        if (await ReadDocument() is not { } text) return;
        var digest = "";
        if (await Ui.Run("Özet çıkarılıyor", (_, _) => digest = OfflineDigest.Create(text))) ShowResult(digest, "Çevrimdışı özet · yapay zekâ kullanılmadı, belge bilgisayarınızdan çıkmadı.");
    }

    private async Task RunAsync()
    {
        var provider = Hub.CurrentProvider;
        if (!Hub.AiReady)
        {
            Ui.Info($"{provider.Info.Name} için henüz ayar yapılmamış.", "Ayarla", () => Ui.Main.Navigate<SettingsPage>("settings").ShowAi());
            return;
        }
        if (await ReadDocument() is not { } text) return;
        var settings = Hub.SettingsFor(provider);
        // Nothing leaves the computer before the user agrees; a local server needs no such question.
        if (!AiProviders.StaysOnThisComputer(settings.Endpoint) && !Hub.Store.AiConsent(provider.Info.Id))
        {
            var (ok, remember) = Ask.SendToAi(provider.Info.Name, provider.Info.Terms, text.Length);
            if (!ok) return;
            if (remember) Hub.Store.SetAiConsent(provider.Info.Id, true);
        }
        SummaryResult? r = null;
        var kind = _kind;
        if (!await Ui.Run(Summarizer.KindName(kind) + " hazırlanıyor", async (p, ct) =>
                r = await new Summarizer().SummarizeAsync(text, kind, provider, settings, new Progress<(double Value, string Text)>(v => p.Report(new BusyProgress(v.Value, v.Text))), ct))) return;
        ShowResult(r!.Markdown, $"{Summarizer.KindName(kind)} · {r.Provider} ({r.Model}) · yapay zekâ hata yapabilir, önemli bilgileri belgeden doğrulayın." + (r.Truncated ? " Belge çok uzun olduğu için yalnızca baş kısmı özetlendi." : ""));
    }

    private void ShowResult(string markdown, string source)
    {
        _markdown = markdown;
        _source.Text = source;
        _source.Visibility = source.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _copy.IsEnabled = _save.IsEnabled = markdown.Length > 0;
        if (markdown.Length == 0) { _result.Content = Empty("Ai", "Özet burada görünecek", "Soldan bir belge ve özet türü seçin."); return; }
        var reader = FlowBridge.Reader(Importers.FromMarkdown(markdown));
        reader.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled; // the page itself scrolls
        reader.PreviewMouseWheel += (s, e) =>
        {
            e.Handled = true;
            ((UIElement)Content).RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        };
        _result.Content = reader;
    }

    private void Save()
    {
        if (Ui.PickSave("Özeti kaydet", Path.Combine(Ui.OutputFolder(), SafePaths.CleanName(_title) + " - özet.docx"), "Word belgesi (*.docx)|*.docx|PDF belgesi (*.pdf)|*.pdf|Markdown (*.md)|*.md|Metin (*.txt)|*.txt") is not { } target) return;
        var doc = Importers.FromMarkdown($"# {_title}\n\n{_markdown}\n\n*{_source.Text}*");
        if (Ui.Try("Özet kaydedilemedi", () =>
            {
                switch (Path.GetExtension(target).ToLowerInvariant())
                {
                    case ".docx": DocxWriter.CreateNew(doc, target); break;
                    case ".pdf": FlowPdfWriter.Write(doc, target); break;
                    case ".md": TextFiles.Write(target, _markdown); break;
                    default: TextFiles.Write(target, doc.ToPlainText()); break;
                }
            })) Ui.Saved("Özet kaydedildi.", target);
    }
}
