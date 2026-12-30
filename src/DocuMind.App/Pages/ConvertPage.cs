using System.IO;
using System.Windows;
using System.Windows.Controls;
using DocuMind.App.Controls;
using DocuMind.App.Services;
using DocuMind.Core.Common;
using DocuMind.Core.Conversion;
using DocuMind.Core.Documents;
using DocuMind.Core.Pdf;

namespace DocuMind.App.Pages;

/// <summary>Batch converter. The target list contains only formats that work for every chosen file.</summary>
public sealed class ConvertPage : PageBase
{
    private sealed class Job(string path)
    {
        public string Path => path;
        public string? Password;
        public string State = "Bekliyor";
        public string Brush = "Faint";
        public ConversionOutcome? Outcome;
    }

    private readonly List<Job> _jobs = [];
    private readonly StackPanel _list = new();
    private readonly ComboBox _target = new();
    private readonly TextBlock _note = Small("");
    private readonly TextBox _folder = new();
    private readonly CheckBox _single = new() { Content = "Görselleri tek PDF'te birleştir", Margin = new Thickness(0, 0, 0, 16), Visibility = Visibility.Collapsed };
    private readonly Button _run;
    private List<ConversionTarget> _targets = [];

    public ConvertPage()
    {
        _run = Btn("Dönüştür", () => _ = RunAsync(), "Primary", "Convert");
        _target.SelectionChanged += (_, _) => ShowNote();
        var head = new DockPanel { LastChildFill = false, Children = { H2("Dosyalar") } };
        var clear = Btn("Listeyi temizle", () => { _jobs.Clear(); Refresh(); }, "Ghost");
        clear.Height = 28;
        clear.VerticalAlignment = VerticalAlignment.Top;
        clear.Margin = new Thickness(0, -4, -6, 0);
        DockPanel.SetDock(clear, Dock.Right);
        head.Children.Add(clear);
        var engine = Small("");
        Loaded += (_, _) => engine.Text = "Bu bilgisayarda bulunan yardımcı motorlar: " + (Hub.Engines.Enabled ? Hub.Engines.Describe() : "Ayarlardan kapatıldı; yerleşik motor kullanılır.");

        Content = Scroll(Stack(Header("Dosya dönüştürücü", "Bir ya da daha çok dosya ekleyin, çıktı biçimini seçin. Özgün dosyalar değişmez, aynı adlı dosyaların üzerine yazılmaz."),
            Columns(16, (Card(Stack(head, _list, Gap(Btn("Dosya ekle", () => Add(Ui.PickFiles("Dönüştürülecek dosyalar", Ui.AllFilter)), icon: "Plus"), top: 12))), Star(1.4)),
                (Card(Stack(H2("Çıktı"), Field("Biçim", _target, bottom: 0), _note, Gap(new Border(), bottom: 14), _single, Field("Kayıt klasörü", FolderBox(_folder)), _run, engine)), Star()))));
    }

    public override void Entered()
    {
        if (_folder.Text.Length == 0) _folder.Text = Ui.OutputFolder();
        Refresh();
    }

    public override bool AcceptFiles(IReadOnlyList<string> files) { Add(files); return true; }

    private void Add(IReadOnlyList<string> files)
    {
        var refused = 0;
        foreach (var f in files)
        {
            if (!File.Exists(f) || Converter.TargetsFor(f).Count == 0) { refused++; continue; }
            if (!_jobs.Any(j => SafePaths.Same(j.Path, f))) _jobs.Add(new Job(f));
        }
        if (refused > 0) Ui.Info($"{refused} dosya bu biçimlerden birine dönüştürülemediği için eklenmedi.");
        Refresh();
    }

    private void Refresh()
    {
        _list.Children.Clear();
        if (_jobs.Count == 0) _list.Children.Add(Empty("Convert", "Dönüştürülecek dosya yok", "Dosya ekleyin ya da buraya sürükleyin: Word, Excel, PowerPoint, PDF, görsel, metin, HTML, CSV."));
        foreach (var j in _jobs.ToList())
        {
            var remove = new Button { Style = Ui.Style("IconBtn"), Width = 28, Height = 28, Content = new Icon { Kind = "Close", Size = 14 }, ToolTip = "Listeden çıkar" };
            remove.Click += (_, _) => { _jobs.Remove(j); Refresh(); };
            var right = Row(new TextBlock { Text = j.State, Foreground = Ui.Brush(j.Brush), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0), MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = j.State });
            if (j.Outcome is { Outputs: [var first, ..] } done)
                right.Children.Add(Btn(done.Outputs.Count == 1 ? "Aç" : "Göster", () => { if (done.Outputs.Count == 1) _ = Ui.Main.OpenFile(first); else Ui.ShowInFolder(first); }, "Ghost"));
            right.Children.Add(remove);
            DockPanel.SetDock(right, Dock.Right);
            var c = FileFormats.CategoryOf(j.Path);
            var icon = new Icon { Kind = Ui.IconOf(c), Size = 18, Foreground = Ui.ColorOf(c), Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(icon, Dock.Left);
            _list.Children.Add(new Border { Background = Ui.Brush("Raised"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 6, 5), Margin = new Thickness(0, 0, 0, 6), MinHeight = 44, Child = new DockPanel { Children = { right, icon, new TextBlock { Text = Path.GetFileName(j.Path), ToolTip = j.Path, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } } } });
        }

        var before = _target.SelectedIndex >= 0 && _target.SelectedIndex < _targets.Count ? _targets[_target.SelectedIndex].Extension : ".pdf";
        IEnumerable<ConversionTarget>? common = null;
        foreach (var j in _jobs)
        {
            var t = Converter.TargetsFor(j.Path);
            common = common is null ? t : common.Where(x => t.Any(y => y.Extension == x.Extension)).ToList();
        }
        _targets = common?.ToList() ?? [];
        _target.ItemsSource = _targets.Select(t => t.Name).ToList();
        _target.SelectedIndex = _targets.Count == 0 ? -1 : Math.Max(0, _targets.FindIndex(t => t.Extension == before));
        _target.IsEnabled = _targets.Count > 0;
        _run.IsEnabled = _targets.Count > 0;
        ShowNote();
        if (_jobs.Count > 1 && _targets.Count == 0) _note.Text = "Listedeki dosyaların ortak bir çıktı biçimi yok. Farklı türleri ayrı ayrı dönüştürün.";
    }

    private ConversionTarget? Target => _target.SelectedIndex >= 0 && _target.SelectedIndex < _targets.Count ? _targets[_target.SelectedIndex] : null;

    private void ShowNote()
    {
        _note.Text = Target?.Note ?? "";
        _single.Visibility = Target?.Extension == ".pdf" && _jobs.Count > 1 && _jobs.All(j => FileFormats.CategoryOf(j.Path) == FileCategory.Image) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunAsync()
    {
        if (Target is not { } target || _jobs.Count == 0) return;
        var folder = _folder.Text;
        var jobs = _jobs.ToList();
        if (_single is { Visibility: Visibility.Visible, IsChecked: true })
        {
            var output = SafePaths.Unique(Path.Combine(folder, "Görseller.pdf"));
            if (await Ui.Run("Görseller birleştiriliyor", (p, ct) => { SafePaths.EnsureWritable(folder); Images.ToPdf(jobs.Select(j => j.Path).ToList(), output, p, ct); }))
            {
                foreach (var j in jobs) (j.State, j.Brush, j.Outcome) = ("Tamamlandı", "Success", new ConversionOutcome([output], ""));
                Ui.Saved("Tek PDF oluşturuldu.", output);
            }
            Refresh();
            return;
        }

        // Passwords are asked before the batch starts, never in the middle of it.
        foreach (var j in jobs.Where(j => FileFormats.CategoryOf(j.Path) == FileCategory.Pdf))
            while (true)
            {
                try { using (PdfFile.Open(j.Path, j.Password)) { } break; }
                catch (PasswordRequiredException e) { if ((j.Password = Ask.Password(Path.GetFileName(j.Path), e.WrongPassword)) is null) break; }
                catch (Exception) { break; } // reported per file below
            }

        await Ui.Run("Dönüştürülüyor", async (progress, ct) =>
        {
            for (var i = 0; i < jobs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (j, n) = (jobs[i], i);
                var text = jobs.Count == 1 ? Path.GetFileName(j.Path) : $"{i + 1} / {jobs.Count}: {Path.GetFileName(j.Path)}";
                progress.Report(new BusyProgress((double)i / jobs.Count, text));
                try
                {
                    var inner = new Progress<double>(v => progress.Report(new BusyProgress((n + v) / jobs.Count, text)));
                    j.Outcome = await Task.Run(() => Hub.Converter.Convert(j.Path, target.Extension, folder, j.Password, inner, ct), ct);
                    (j.State, j.Brush) = ($"Tamamlandı · {j.Outcome.Engine}", "Success");
                }
                catch (OperationCanceledException) { (j.State, j.Brush) = ("İptal edildi", "Faint"); throw; }
                catch (Exception e)
                {
                    Log.Error("Dönüştürme", e);
                    (j.State, j.Brush, j.Outcome) = (ErrorText.Describe(e), "Danger", null);
                }
            }
        });
        Refresh();
        int ok = jobs.Count(j => j.Brush == "Success"), bad = jobs.Count(j => j.Brush == "Danger");
        if (ok > 0) Ui.Saved($"{ok} dosya dönüştürüldü." + (bad > 0 ? $" {bad} dosya dönüştürülemedi." : ""), jobs.First(j => j.Outcome is not null).Outcome!.Outputs[0]);
        else if (bad > 0) Ui.Error(jobs.Count == 1 ? jobs[0].State : "Dosyalar dönüştürülemedi. Nedenleri listede görebilirsiniz.");
    }
}
