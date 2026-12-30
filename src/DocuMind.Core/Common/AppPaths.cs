namespace DocuMind.Core.Common;

/// <summary>Per-user locations. DOCUMIND_HOME overrides the root (used by tests and portable setups).</summary>
public static class AppPaths
{
    private static string? _root;

    public static string Root
    {
        get => _root ??= Ensure(Environment.GetEnvironmentVariable("DOCUMIND_HOME") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DocuMind"));
        set => _root = Ensure(value);
    }

    public static string Database => Path.Combine(Root, "documind.db");
    public static string Logs => Ensure(Path.Combine(Root, "logs"));
    public static string Temp => Ensure(Path.Combine(Root, "temp"));

    /// <summary>Optional, user-supplied OCR language files.</summary>
    public static string UserTessdata => Ensure(Path.Combine(Root, "tessdata"));

    public static string BundledAssets => Path.Combine(AppContext.BaseDirectory, "assets");

    private static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }
}
