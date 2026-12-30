using DocuMind.Core.Common;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace DocuMind.Core.Archives;

public sealed record ArchiveItem(string Path, long Size, long CompressedSize, DateTime? Modified, bool IsFolder, bool IsEncrypted)
{
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('/', '\\'));
}

public sealed record ExtractResult(int Files, IReadOnlyList<string> Skipped);

/// <summary>ZIP and RAR (including RAR5) browsing and extraction with protection against hostile archives.</summary>
public static class ArchiveFile
{
    private const long MaxTotal = 20L * 1024 * 1024 * 1024;
    private const int MaxRatio = 1000;

    public static List<ArchiveItem> List(string path, string? password = null) => Use(path, password, archive =>
        archive.Entries.Where(e => !string.IsNullOrEmpty(e.Key))
            .Select(e => new ArchiveItem(e.Key!.Replace('\\', '/'), e.Size, e.CompressedSize, e.LastModifiedTime, e.IsDirectory, e.IsEncrypted))
            .OrderBy(e => e.Path, StringComparer.CurrentCultureIgnoreCase).ToList());

    /// <param name="only">Entry paths to extract; null extracts everything. A folder path includes its content.</param>
    public static ExtractResult Extract(string path, string folder, IReadOnlyCollection<string>? only = null, string? password = null,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        SafePaths.EnsureWritable(folder);
        return Use(path, password, archive =>
        {
            var skipped = new List<string>();
            var files = 0;
            long written = 0;
            var wanted = archive.Entries.Where(e => !e.IsDirectory && Selected(e.Key)).ToList();
            var expected = wanted.Sum(e => Math.Max(0, e.Size));
            if (expected > MaxTotal) throw new DocuMindException($"Arşivin açılmış boyutu çok büyük ({FileFormats.SizeText(expected)}).");
            if (new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder))!) is { IsReady: true } d && d.AvailableFreeSpace < expected)
                throw new DocuMindException("Diskte arşivi açmak için yeterli boş alan yok.");

            foreach (var e in wanted)
            {
                ct.ThrowIfCancellationRequested();
                if (!string.IsNullOrEmpty(e.LinkTarget)) { skipped.Add($"{e.Key} (bağlantı dosyası)"); continue; }
                string target;
                try { target = SafePaths.ResolveInside(folder, e.Key!); }
                catch (DocuMindException) { skipped.Add($"{e.Key} (güvenli olmayan yol)"); continue; }

                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                target = SafePaths.Unique(target);
                var limit = Math.Max(100L * 1024 * 1024, Math.Max(1, e.CompressedSize) * MaxRatio);
                try
                {
                    using var input = e.OpenEntryStream();
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
                    var buffer = new byte[128 * 1024];
                    long size = 0;
                    int n;
                    while ((n = input.Read(buffer)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        if ((size += n) > limit || (written += n) > MaxTotal)
                            throw new DocuMindException("Arşiv olağan dışı biçimde büyüyor (sıkıştırma bombası olabilir). Çıkarma durduruldu.");
                        output.Write(buffer, 0, n);
                        if (expected > 0) progress?.Report(Math.Min(1, (double)written / expected));
                    }
                }
                catch
                {
                    TempFiles.TryDelete(target); // no half-written files
                    throw;
                }
                if (e.LastModifiedTime is { } time) TrySetTime(target, time);
                files++;
            }
            progress?.Report(1);
            return new ExtractResult(files, skipped);
        });

        bool Selected(string? key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            if (only is null) return true;
            var k = key.Replace('\\', '/');
            return only.Any(o => k == o || k.StartsWith(o.TrimEnd('/') + "/", StringComparison.Ordinal));
        }
    }

    private static void TrySetTime(string path, DateTime time)
    {
        try { File.SetLastWriteTime(path, time); }
        catch (Exception e) when (e is IOException or ArgumentOutOfRangeException or UnauthorizedAccessException) { }
    }

    private static T Use<T>(string path, string? password, Func<IArchive, T> use)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            using var archive = ArchiveFactory.OpenArchive(stream, new ReaderOptions { Password = string.IsNullOrEmpty(password) ? null : password, LeaveStreamOpen = true });
            if (archive.Type is not (ArchiveType.Zip or ArchiveType.Rar)) throw new DocuMindException("Yalnızca ZIP ve RAR arşivleri desteklenir.");
            return use(archive);
        }
        catch (CryptographicException) { throw new PasswordRequiredException(!string.IsNullOrEmpty(password)); }
        catch (MultiVolumeExtractionException) { throw new DocuMindException("Çok parçalı arşivler desteklenmiyor. Parçaları birleştirip yeniden deneyin."); }
        catch (Exception e) when (e is SharpCompressException or InvalidOperationException or InvalidDataException or IndexOutOfRangeException or EndOfStreamException or NullReferenceException)
        {
            if (e.Message.Contains("password", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("encrypt", StringComparison.OrdinalIgnoreCase))
                throw new PasswordRequiredException(!string.IsNullOrEmpty(password));
            throw new DocuMindException("Arşiv bozuk ya da desteklenmeyen bir özellik kullanıyor.", e);
        }
    }
}
