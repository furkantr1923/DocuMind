using DocuMind.Core.Common;

namespace DocuMind.Core.Files;

public sealed record FileItem(string Path, string Name, bool IsFolder, long Size, DateTime Modified)
{
    public string TypeName => IsFolder ? "Klasör" : FileFormats.TypeName(Path);
    public FileCategory Category => IsFolder ? FileCategory.Other : FileFormats.CategoryOf(Path);
}

/// <summary>Moves files to the Windows Recycle Bin. Implemented by the desktop application.</summary>
public interface IRecycler
{
    void Recycle(string path);
}

public static class FileManager
{
    public static List<FileItem> List(string folder, bool onlySupported = false)
    {
        var dir = new DirectoryInfo(folder);
        if (!dir.Exists) throw new DirectoryNotFoundException();
        var items = new List<FileItem>();
        foreach (var i in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System }))
            if (ToItem(i) is { } item && (item.IsFolder || !onlySupported || item.Category != FileCategory.Other)) items.Add(item);
        return items;
    }

    public static FileItem? ToItem(FileSystemInfo i)
    {
        try
        {
            return i is FileInfo f ? new FileItem(f.FullName, f.Name, false, f.Length, f.LastWriteTime) : new FileItem(i.FullName, i.Name, true, 0, i.LastWriteTime);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string CreateFolder(string parent, string name)
    {
        if (SafePaths.ValidateName(name) is { } problem) throw new DocuMindException(problem);
        var path = Path.Combine(parent, name);
        if (Directory.Exists(path) || File.Exists(path)) throw new DocuMindException("Bu adda bir öğe zaten var.");
        Directory.CreateDirectory(path);
        return path;
    }

    public static string Rename(string path, string newName)
    {
        if (SafePaths.ValidateName(newName) is { } problem) throw new DocuMindException(problem);
        var target = Path.Combine(Path.GetDirectoryName(path)!, newName);
        if (path == target) return path;
        var onlyCase = SafePaths.Same(path, target);
        if (!onlyCase && (File.Exists(target) || Directory.Exists(target))) throw new DocuMindException("Bu adda bir öğe zaten var.");
        if (Directory.Exists(path)) Directory.Move(path, target);
        else File.Move(path, target);
        return target;
    }

    /// <summary>Copies a file or folder. A name that is taken gets a number; nothing is replaced.</summary>
    public static string Copy(string source, string targetFolder, CancellationToken ct = default)
    {
        Guard(source, targetFolder);
        var target = SafePaths.Unique(Path.Combine(targetFolder, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar))));
        if (Directory.Exists(source)) CopyFolder(new DirectoryInfo(source), target, ct);
        else File.Copy(source, target);
        return target;
    }

    public static string Move(string source, string targetFolder, CancellationToken ct = default)
    {
        Guard(source, targetFolder);
        if (SafePaths.Same(Path.GetDirectoryName(source)!, targetFolder)) return source;
        var target = SafePaths.Unique(Path.Combine(targetFolder, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar))));
        if (!Directory.Exists(source)) File.Move(source, target);
        else if (string.Equals(Path.GetPathRoot(Path.GetFullPath(source)), Path.GetPathRoot(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase)) Directory.Move(source, target);
        else
        {
            // Folders cannot be moved across drives in one step: copy everything first, delete only afterwards.
            CopyFolder(new DirectoryInfo(source), target, ct);
            Directory.Delete(source, true);
        }
        return target;
    }

    private static void Guard(string source, string targetFolder)
    {
        if (!Directory.Exists(targetFolder)) throw new DirectoryNotFoundException();
        if (!Directory.Exists(source))
        {
            if (!File.Exists(source)) throw new FileNotFoundException("", source);
            return;
        }
        var s = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var t = Path.GetFullPath(targetFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (t.StartsWith(s, StringComparison.OrdinalIgnoreCase)) throw new DocuMindException("Klasör kendi içine kopyalanamaz ya da taşınamaz.");
    }

    private static void CopyFolder(DirectoryInfo source, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(target);
        foreach (var f in source.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            f.CopyTo(Path.Combine(target, f.Name));
        }
        foreach (var d in source.EnumerateDirectories())
            if (!d.Attributes.HasFlag(FileAttributes.ReparsePoint)) CopyFolder(d, Path.Combine(target, d.Name), ct);
    }

    public const int MaxResults = 2000;

    /// <summary>
    /// Walks the folder on demand: no index and no background scanning. Every word of the query must appear in the name;
    /// a query such as ".pdf" or "*.pdf" filters by extension.
    /// </summary>
    public static IEnumerable<FileItem> Search(string root, string query, FileCategory? category = null, CancellationToken ct = default)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var extensions = words.Where(w => w.StartsWith('.') || w.StartsWith("*.")).Select(w => w.TrimStart('*').ToLowerInvariant()).ToHashSet();
        words = words.Where(w => !(w.StartsWith('.') || w.StartsWith("*."))).Select(TurkishText.Fold).ToList();
        if (words.Count == 0 && extensions.Count == 0 && category is null) yield break;

        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        var count = 0;
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            ct.ThrowIfCancellationRequested();
            if (extensions.Count > 0 && !extensions.Contains(file.Extension.ToLowerInvariant())) continue;
            if (category is { } c && FileFormats.CategoryOf(file.Name) != c) continue;
            var name = TurkishText.Fold(file.Name);
            if (!words.All(w => name.Contains(w, StringComparison.Ordinal))) continue;
            if (ToItem(file) is not { } item) continue;
            yield return item;
            if (++count >= MaxResults) yield break;
        }
    }
}
