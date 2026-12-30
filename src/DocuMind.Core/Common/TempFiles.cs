namespace DocuMind.Core.Common;

/// <summary>
/// Working copies live in one folder per process under the user's own profile, with random names,
/// and are removed on exit. Leftovers from a crash are removed at the next start.
/// </summary>
public static class TempFiles
{
    private static readonly Lazy<string> SessionDir = new(() =>
    {
        var dir = Path.Combine(AppPaths.Temp, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    });

    public static string Session => SessionDir.Value;

    public static string NewFile(string extension)
        => Path.Combine(Session, Guid.NewGuid().ToString("N") + (extension.StartsWith('.') ? extension : "." + extension));

    public static string NewDirectory()
    {
        var dir = Path.Combine(Session, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Deletes a working copy. Anything outside this session's own folder is refused, so a mix-up of paths can never
    /// remove a user's document.
    /// </summary>
    public static void DeleteWorkingCopy(string? path)
    {
        if (string.IsNullOrEmpty(path) || !SessionDir.IsValueCreated) return;
        var full = Path.GetFullPath(path);
        if (full.StartsWith(Session + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) TryDelete(full);
    }

    public static void EndSession()
    {
        if (SessionDir.IsValueCreated) TryDelete(SessionDir.Value);
    }

    /// <summary>Size of leftover temporary data, excluding the running session.</summary>
    public static long LeftoverBytes() => Leftovers().Sum(d => SafeSize(d));

    public static int CleanLeftovers()
    {
        var removed = 0;
        foreach (var dir in Leftovers().ToList())
        {
            TryDelete(dir);
            if (!Directory.Exists(dir)) removed++;
        }
        return removed;
    }

    private static IEnumerable<string> Leftovers()
        => Directory.EnumerateDirectories(AppPaths.Temp)
            .Where(d => !SessionDir.IsValueCreated || d != SessionDir.Value)
            .Where(d => !BelongsToRunningProcess(Path.GetFileName(d)));

    private static bool BelongsToRunningProcess(string name)
    {
        if (!int.TryParse(name.Split('-')[0], out var pid)) return false;
        if (pid == Environment.ProcessId) return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return p.ProcessName.Contains("DocuMind", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    private static long SafeSize(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}
