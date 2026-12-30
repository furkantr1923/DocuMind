namespace DocuMind.Core.Common;

public static class SafePaths
{
    private static readonly char[] Invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Returns null when the name is usable, otherwise the reason in Turkish.</summary>
    public static string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Ad boş olamaz.";
        if (name.Length > 200) return "Ad çok uzun.";
        if (name.IndexOfAny(Invalid) >= 0 || name.Any(char.IsControl)) return "Ad şu karakterleri içeremez: < > : \" / \\ | ? *";
        if (name.EndsWith(' ') || name.EndsWith('.')) return "Ad boşluk ya da nokta ile bitemez.";
        if (Reserved.Contains(name.Split('.')[0])) return "Bu ad Windows tarafından ayrılmıştır.";
        return null;
    }

    public static string CleanName(string name)
    {
        var chars = name.Select(c => Invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        var clean = new string(chars).TrimEnd(' ', '.');
        if (clean.Length == 0) clean = "belge";
        return Reserved.Contains(clean.Split('.')[0]) ? "_" + clean : clean;
    }

    /// <summary>"rapor.pdf" → "rapor (2).pdf" when the first is taken.</summary>
    public static string Unique(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    public static bool Same(string a, string b)
        => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves an archive entry inside <paramref name="root"/>. Absolute paths, drive letters, stream names and
    /// "..", which could write outside the target folder ("zip slip"), are rejected.
    /// </summary>
    public static string ResolveInside(string root, string entryName)
    {
        var normalized = entryName.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':') || normalized.Contains('\0'))
            throw new DocuMindException($"Arşivde güvenli olmayan bir yol var: {entryName}");
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").ToArray();
        if (parts.Length == 0 || parts.Contains(".."))
            throw new DocuMindException($"Arşivde güvenli olmayan bir yol var: {entryName}");

        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine([rootFull, .. parts.Select(CleanName)]));
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new DocuMindException($"Arşivde güvenli olmayan bir yol var: {entryName}");
        return full;
    }

    /// <summary>Checks that the folder exists (or can be created) and is writable.</summary>
    public static void EnsureWritable(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new DocuMindException("Çıktı klasörü seçilmedi.");
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".documind-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new DocuMindException($"Çıktı klasörüne yazılamıyor: {folder}", e);
        }
    }

    /// <summary>
    /// Writes through a temporary sibling and then swaps it in, so that a failure midway never damages an existing file.
    /// </summary>
    public static void WriteAtomically(string destination, Action<string> write)
    {
        var full = Path.GetFullPath(destination);
        var dir = Path.GetDirectoryName(full)!;
        EnsureWritable(dir);
        var temp = Path.Combine(dir, $".~{Guid.NewGuid():N}{Path.GetExtension(full)}");
        try
        {
            write(temp);
            if (!File.Exists(temp)) throw new DocuMindException("Çıktı dosyası oluşturulamadı.");
            Swap(temp, full);
        }
        finally
        {
            TempFiles.TryDelete(temp);
        }
    }

    /// <summary>
    /// Windows refuses to replace a file that DocuMind itself still has open, but allows renaming it. In that case the old
    /// file steps aside first and comes back if the new one cannot take its place.
    /// </summary>
    private static void Swap(string temp, string full)
    {
        try { File.Move(temp, full, true); }
        catch (Exception e) when (OperatingSystem.IsWindows() && (e is IOException or UnauthorizedAccessException) && CanStepAside(full))
        {
            var aside = Path.Combine(Path.GetDirectoryName(full)!, $".~{Guid.NewGuid():N}.eski");
            File.Move(full, aside);
            try { File.Move(temp, full); }
            catch { File.Move(aside, full); throw; }
            TempFiles.TryDelete(aside);
        }
    }

    private static bool CanStepAside(string path) => File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) == 0;
}
