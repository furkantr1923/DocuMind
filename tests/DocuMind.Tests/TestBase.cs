using DocuMind.Core.Common;
using DocuMind.Core.Conversion;
using DocuMind.Core.Pdf;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DocuMind.Tests;

/// <summary>Gives each test its own folder and keeps user data away from the real profile.</summary>
public abstract class TestBase : IDisposable
{
    private static readonly string Home = Directory.CreateTempSubdirectory("documind-home-").FullName;
    static TestBase() => AppPaths.Root = Home;

    protected string Dir { get; } = Directory.CreateTempSubdirectory("documind-test-").FullName;
    protected static readonly ExternalEngines NoEngines = new() { Enabled = false };

    protected static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
    protected string Out(string name) => Path.Combine(Dir, name);

    /// <summary>A PDF whose pages contain "Sayfa 1", "Sayfa 2", …</summary>
    protected string MakePdf(string name, int pages, string prefix = "Sayfa")
    {
        var doc = new Core.Documents.RichDocument();
        for (var i = 1; i <= pages; i++)
        {
            var p = Core.Documents.ParagraphBlock.Of($"{prefix} {i}", 20);
            p.PageBreakBefore = i > 1;
            doc.Blocks.Add(p);
        }
        Core.Documents.FlowPdfWriter.Write(doc, Out(name));
        return Out(name);
    }

    protected static List<string> PageTexts(string pdf, string? password = null)
    {
        using var f = PdfFile.Open(pdf, password);
        return Enumerable.Range(0, f.PageCount).Select(i => f.GetText(i).Trim()).ToList();
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }
}
