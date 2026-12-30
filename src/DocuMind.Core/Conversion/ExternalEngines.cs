using System.Diagnostics;
using System.Runtime.Versioning;
using DocuMind.Core.Common;

namespace DocuMind.Core.Conversion;

/// <summary>
/// Optional helpers that are used only when already installed: Microsoft Office or LibreOffice for full-fidelity Office
/// conversion, and Edge/Chrome for HTML. DocuMind never downloads or requires them.
/// </summary>
public sealed class ExternalEngines
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    public bool Enabled { get; set; } = true;
    public string? LibreOffice { get; init; } = FindLibreOffice();
    public string? Browser => Browsers.FirstOrDefault();
    private string[] Browsers { get; } = FindBrowsers();
    public bool HasOffice(string extension) => OperatingSystem.IsWindows() && ProgId(extension) is { } id && Type.GetTypeFromProgID(id) is not null;

    public string Describe()
    {
        var found = new List<string>();
        if (HasOffice(".docx") || HasOffice(".xlsx") || HasOffice(".pptx")) found.Add("Microsoft Office");
        if (LibreOffice is not null) found.Add("LibreOffice");
        if (Browser is not null) found.Add(Path.GetFileNameWithoutExtension(Browser).Contains("edge", StringComparison.OrdinalIgnoreCase) ? "Microsoft Edge" : "Chrome");
        return found.Count == 0 ? "Bulunamadı; yerleşik motor kullanılır." : string.Join(", ", found);
    }

    private static string? ProgId(string ext) => ext.ToLowerInvariant() switch
    {
        ".doc" or ".docx" => "Word.Application",
        ".xls" or ".xlsx" => "Excel.Application",
        ".ppt" or ".pptx" => "PowerPoint.Application",
        _ => null
    };

    /// <summary>Name of the engine that produced <paramref name="output"/>, or null when none could.</summary>
    public string? ToPdf(string source, string output, CancellationToken ct = default)
    {
        if (!Enabled) return null;
        if (OperatingSystem.IsWindows() && HasOffice(Path.GetExtension(source)) && RunOffice(source, output, ct)) return "Microsoft Office";
        return TryConvert(source, "pdf", output, ct) ? "LibreOffice" : null;
    }

    /// <summary>DOC → DOCX or PPT → PPTX with an installed office suite.</summary>
    public bool Modernize(string source, string output, CancellationToken ct = default)
    {
        if (!Enabled) return false;
        if (OperatingSystem.IsWindows() && HasOffice(Path.GetExtension(source)) && RunOffice(source, output, ct)) return true;
        return TryConvert(source, Path.GetExtension(output).TrimStart('.'), output, ct);
    }

    public bool TryConvert(string source, string format, string output, CancellationToken ct = default)
    {
        if (!Enabled || LibreOffice is null) return false;
        var folder = TempFiles.NewDirectory();
        try
        {
            // A private profile avoids clashing with a LibreOffice window the user has open.
            var profile = new Uri(Path.Combine(folder, "profil") + Path.DirectorySeparatorChar).AbsoluteUri;
            var ok = Run(LibreOffice, [$"-env:UserInstallation={profile}", "--headless", "--norestore", "--nolockcheck", "--convert-to", format, "--outdir", folder, Path.GetFullPath(source)], ct);
            var made = Path.Combine(folder, Path.GetFileNameWithoutExtension(source) + "." + format);
            if (!ok || !File.Exists(made) || new FileInfo(made).Length == 0) return false;
            File.Move(made, output, true);
            return true;
        }
        finally { TempFiles.TryDelete(folder); }
    }

    /// <summary>Prints a local HTML file with the installed browser. Network access is switched off for privacy.</summary>
    public bool HtmlToPdf(string html, string output, CancellationToken ct = default)
    {
        return Enabled && Browsers.Any(b => PrintHtml(b, html, output, ct));
    }

    private static bool PrintHtml(string browser, string html, string output, CancellationToken ct)
    {
        var profile = TempFiles.NewDirectory();
        try
        {
            var made = Path.Combine(profile, "cikti.pdf");
            List<string> args = ["--headless=new", "--disable-gpu", "--do-not-de-elevate", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync", "--disable-background-networking",
                "--host-resolver-rules=MAP * ~NOTFOUND", $"--user-data-dir={profile}", "--no-pdf-header-footer", $"--print-to-pdf={made}", new Uri(Path.GetFullPath(html)).AbsoluteUri];
            if (!OperatingSystem.IsWindows() && Environment.UserName == "root") args.InsertRange(0, ["--no-sandbox", "--disable-dev-shm-usage"]); // CI containers only
            Run(browser, args, ct, 15);
            for (var i = 0; i < 20 && !File.Exists(made); i++) Thread.Sleep(100); // the launcher may exit first
            if (!File.Exists(made) || new FileInfo(made).Length == 0)
            {
                Log.Warn($"{Path.GetFileName(browser)} PDF oluşturmadı.");
                return false;
            }
            File.Move(made, output, true);
            return true;
        }
        finally { TempFiles.TryDelete(profile); }
    }

    private static bool Run(string exe, IEnumerable<string> args, CancellationToken ct, int seconds = 180)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(info);
            if (p is null) return false;
            p.OutputDataReceived += static (_, _) => { };
            p.ErrorDataReceived += static (_, _) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(TimeSpan.FromSeconds(seconds));
            try { p.WaitForExitAsync(stop.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch (InvalidOperationException) { }
                ct.ThrowIfCancellationRequested();
                Log.Warn($"{Path.GetFileName(exe)} zamanında yanıt vermedi.");
                return false;
            }
            return p.ExitCode == 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            Log.Warn($"{Path.GetFileName(exe)} çalıştırılamadı.", e);
            return false;
        }
    }

    // ---- Microsoft Office automation (late bound: no interop assemblies needed) ------------------------------------

    [SupportedOSPlatform("windows")]
    private static bool RunOffice(string source, string output, CancellationToken ct)
    {
        var ok = false;
        var worker = new Thread(() =>
        {
            try
            {
                switch (ProgId(Path.GetExtension(source)))
                {
                    case "Word.Application": Word(source, output); break;
                    case "Excel.Application": Excel(source, output); break;
                    case "PowerPoint.Application": PowerPoint(source, output); break;
                }
                ok = File.Exists(output) && new FileInfo(output).Length > 0;
            }
            catch (Exception e) { Log.Warn("Microsoft Office ile dönüştürme başarısız oldu; başka bir motor denenecek.", e); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        var until = DateTime.UtcNow + Limit;
        while (!worker.Join(200))
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow > until) return false;
        }
        return ok;
    }

    private const int DisableMacros = 3;

    [SupportedOSPlatform("windows")]
    private static dynamic Create(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)!)!;

    [SupportedOSPlatform("windows")]
    private static void Word(string source, string output)
    {
        dynamic app = Create("Word.Application");
        try
        {
            app.Visible = false;
            app.DisplayAlerts = 0;
            app.AutomationSecurity = DisableMacros;
            dynamic doc = app.Documents.Open(source, false, true, false);
            if (output.EndsWith(".docx")) doc.SaveAs2(output, 16);
            else doc.ExportAsFixedFormat(output, 17);
            doc.Close(0);
        }
        finally { app.Quit(0); }
    }

    [SupportedOSPlatform("windows")]
    private static void Excel(string source, string output)
    {
        dynamic app = Create("Excel.Application");
        try
        {
            app.Visible = false;
            app.DisplayAlerts = false;
            app.AutomationSecurity = DisableMacros;
            dynamic book = app.Workbooks.Open(source, 0, true);
            book.ExportAsFixedFormat(0, output);
            book.Close(false);
        }
        finally { app.Quit(); }
    }

    [SupportedOSPlatform("windows")]
    private static void PowerPoint(string source, string output)
    {
        dynamic app = Create("PowerPoint.Application");
        var alone = app.Presentations.Count == 0; // PowerPoint is single-instance: do not close the user's window
        try
        {
            app.AutomationSecurity = DisableMacros;
            dynamic deck = app.Presentations.Open(source, -1, 0, 0);
            deck.SaveAs(output, output.EndsWith(".pptx") ? 24 : 32);
            deck.Close();
        }
        finally { if (alone) app.Quit(); }
    }

    // ---- discovery ------------------------------------------------------------------------------------------------

    private static string? FindLibreOffice() => OperatingSystem.IsWindows()
        ? First(ProgramFolders().Select(f => Path.Combine(f, "LibreOffice", "program", "soffice.com")))
        : First(["/usr/bin/soffice", "/usr/lib/libreoffice/program/soffice"]);

    private static string[] FindBrowsers() => (OperatingSystem.IsWindows()
        ? ProgramFolders().Select(f => Path.Combine(f, "Microsoft", "Edge", "Application", "msedge.exe"))
            .Concat(ProgramFolders().Select(f => Path.Combine(f, "Google", "Chrome", "Application", "chrome.exe")))
        : ["/usr/bin/google-chrome", "/usr/bin/chromium"]).Where(File.Exists).ToArray();

    private static IEnumerable<string> ProgramFolders() => new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
    }.Where(f => f.Length > 0);

    private static string? First(IEnumerable<string> paths) => paths.FirstOrDefault(File.Exists);
}
