using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DocuMind.Core.Common;
using DocuMind.Core.Pdf;

namespace DocuMind.App.Services;

/// <summary>Everything is printed through PDF, so paper always matches the PDF export.</summary>
public static class Printing
{
    public static async Task PrintAsync(PdfSource source, string title)
    {
        PdfFile pdf;
        try
        {
            pdf = PdfFile.Open(source.Path, source.Password);
            pdf.Require(PdfRights.Print);
        }
        catch (Exception e) { Ui.Error(e, "Yazdırma"); return; }

        using (pdf)
        {
            var dialog = new PrintDialog { UserPageRangeEnabled = true, MinPage = 1, MaxPage = (uint)pdf.PageCount };
            try { if (dialog.ShowDialog() != true) return; }
            catch (Exception e) { Ui.Error(new DocuMindException("Yazıcı bulunamadı ya da yazıcı hizmeti çalışmıyor.", e), "Yazdırma"); return; }

            var range = dialog.PageRangeSelection == PageRangeSelection.UserPages ? (dialog.PageRange.PageFrom - 1, dialog.PageRange.PageTo - 1) : (0, pdf.PageCount - 1);
            var ok = await Ui.Run("Yazdırılıyor", async (p, ct) =>
            {
                var paginator = new PdfPaginator(pdf, Math.Max(0, range.Item1), Math.Min(pdf.PageCount - 1, range.Item2), new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight),
                    v => { ct.ThrowIfCancellationRequested(); p.Report(new BusyProgress(v)); });
                await Task.Yield();
                dialog.PrintDocument(paginator, $"DocuMind – {title}");
            });
            if (ok) Ui.Success("Belge yazıcıya gönderildi.");
        }
    }

    private sealed class PdfPaginator(PdfFile pdf, int first, int last, Size paper, Action<double> progress) : DocumentPaginator
    {
        public override bool IsPageCountValid => true;
        public override int PageCount => last - first + 1;
        public override Size PageSize { get; set; } = paper;
        public override IDocumentPaginatorSource? Source => null;

        public override DocumentPage GetPage(int number)
        {
            progress((number + 1.0) / PageCount);
            var page = first + number;
            var size = pdf.GetPageSize(page);
            var r = pdf.Render(page, 300 / 72.0, printing: true);
            var image = Ui.Bitmap(r.Bgra, r.Width, r.Height);
            // Landscape pages are turned to fill the paper, and nothing is enlarged beyond its real size.
            var turn = size.Width > size.Height != PageSize.Width > PageSize.Height;
            double pw = turn ? PageSize.Height : PageSize.Width, ph = turn ? PageSize.Width : PageSize.Height;
            double w = size.Width * 96 / 72, h = size.Height * 96 / 72, k = Math.Min(1, Math.Min(pw / w, ph / h));
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                if (turn)
                {
                    dc.PushTransform(new TranslateTransform(PageSize.Width, 0));
                    dc.PushTransform(new RotateTransform(90));
                }
                dc.DrawImage(image, new Rect((pw - w * k) / 2, (ph - h * k) / 2, w * k, h * k));
            }
            return new DocumentPage(visual, PageSize, new Rect(PageSize), new Rect(PageSize));
        }
    }
}
