using System.Globalization;
using DocuMind.Core.Common;

namespace DocuMind.Core.Data;

/// <summary>Encrypts small secrets (AI keys). The Windows implementation uses DPAPI, bound to the user account.</summary>
public interface ISecretProtector
{
    string Protect(string plain);
    string? Unprotect(string cipher);
}

public sealed record RecentItem(string Path, DateTime OpenedAt);
public sealed record FavoriteItem(string Path, bool IsFolder);

public enum StartPage { Dashboard, MyDocuments, LastDocuments }
public enum EngineChoice { Automatic, BuiltInOnly }

/// <summary>Settings, recent files and favourites. Paths only: documents stay where they are.</summary>
public sealed class UserStore(Database db, ISecretProtector protector)
{
    public const int MaxRecents = 100;

    // ---- raw settings ----
    public string? Get(string key)
        => db.Query("SELECT value FROM settings WHERE key=$k", r => r.GetString(0), ("$k", key)).FirstOrDefault();

    public void Set(string key, string? value)
    {
        if (value is null) db.Execute("DELETE FROM settings WHERE key=$k", ("$k", key));
        else db.Execute("INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$k", key), ("$v", value));
    }

    private bool GetBool(string key, bool fallback) => Get(key) is { } v ? v == "1" : fallback;
    private void SetBool(string key, bool v) => Set(key, v ? "1" : "0");
    private double GetNumber(string key, double fallback)
        => double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
    private T GetEnum<T>(string key, T fallback) where T : struct, Enum
        => Enum.TryParse<T>(Get(key), out var v) && Enum.IsDefined(v) ? v : fallback;

    // ---- typed settings ----
    public string OutputFolder
    {
        get => Get("output.folder") is { Length: > 0 } f ? f
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DocuMind");
        set => Set("output.folder", value);
    }

    public bool OpenInTab { get => GetBool("open.inTab", true); set => SetBool("open.inTab", value); }
    public bool OpenUnsupportedExternally { get => GetBool("open.external", true); set => SetBool("open.external", value); }
    public StartPage StartPage { get => GetEnum("start.page", StartPage.Dashboard); set => Set("start.page", value.ToString()); }
    public bool StartMaximized { get => GetBool("start.maximized", false); set => SetBool("start.maximized", value); }
    public bool KeepRecents { get => GetBool("recents.keep", true); set => SetBool("recents.keep", value); }
    public bool CleanTempOnStart { get => GetBool("temp.cleanOnStart", true); set => SetBool("temp.cleanOnStart", value); }
    public bool Animations { get => GetBool("ui.animations", true); set => SetBool("ui.animations", value); }
    public double PdfZoom { get => GetNumber("pdf.zoom", 0); set => Set("pdf.zoom", value.ToString(CultureInfo.InvariantCulture)); }
    public EngineChoice Engine { get => GetEnum("convert.engine", EngineChoice.Automatic); set => Set("convert.engine", value.ToString()); }
    public string OcrLanguage { get => Get("ocr.language") ?? "tur+eng"; set => Set("ocr.language", value); }
    public string AiProvider { get => Get("ai.provider") ?? "gemini"; set => Set("ai.provider", value); }

    public string? AiModel(string provider) => Get($"ai.{provider}.model");
    public void SetAiModel(string provider, string? model) => Set($"ai.{provider}.model", string.IsNullOrWhiteSpace(model) ? null : model.Trim());
    public string? AiEndpoint(string provider) => Get($"ai.{provider}.endpoint");
    public void SetAiEndpoint(string provider, string? url) => Set($"ai.{provider}.endpoint", string.IsNullOrWhiteSpace(url) ? null : url.Trim());

    public string? AiKey(string provider) => Get($"ai.{provider}.key") is { Length: > 0 } c ? protector.Unprotect(c) : null;
    public void SetAiKey(string provider, string? key)
        => Set($"ai.{provider}.key", string.IsNullOrWhiteSpace(key) ? null : protector.Protect(key.Trim()));

    /// <summary>The user ticked "do not ask again" for this provider.</summary>
    public bool AiConsent(string provider) => GetBool($"ai.{provider}.consent", false);
    public void SetAiConsent(string provider, bool v) => SetBool($"ai.{provider}.consent", v);

    // ---- recents ----
    public void AddRecent(string path)
    {
        if (!KeepRecents) return;
        db.Execute(
            """
            INSERT INTO recents(path,opened_at) VALUES($p,$t) ON CONFLICT(path) DO UPDATE SET opened_at=$t;
            DELETE FROM recents WHERE path NOT IN (SELECT path FROM recents ORDER BY opened_at DESC LIMIT $max);
            """, ("$p", Path.GetFullPath(path)), ("$t", DateTime.UtcNow.Ticks), ("$max", MaxRecents));
    }

    public List<RecentItem> Recents(int take = MaxRecents)
        => db.Query("SELECT path, opened_at FROM recents ORDER BY opened_at DESC LIMIT $n",
            r => new RecentItem(r.GetString(0), new DateTime(r.GetInt64(1), DateTimeKind.Utc).ToLocalTime()), ("$n", take));

    public void RemoveRecent(string path) => db.Execute("DELETE FROM recents WHERE path=$p", ("$p", path));
    public void ClearRecents() => db.Execute("DELETE FROM recents");

    // ---- favourites ----
    public List<FavoriteItem> Favorites()
        => db.Query("SELECT path, is_folder FROM favorites ORDER BY added_at",
            r => new FavoriteItem(r.GetString(0), r.GetInt64(1) == 1));

    public bool IsFavorite(string path)
        => db.Query("SELECT 1 FROM favorites WHERE path=$p", _ => true, ("$p", Path.GetFullPath(path))).Count > 0;

    public bool ToggleFavorite(string path)
    {
        var full = Path.GetFullPath(path);
        if (IsFavorite(full))
        {
            db.Execute("DELETE FROM favorites WHERE path=$p", ("$p", full));
            return false;
        }
        db.Execute("INSERT INTO favorites(path,is_folder,added_at) VALUES($p,$f,$t)",
            ("$p", full), ("$f", Directory.Exists(full) ? 1 : 0), ("$t", DateTime.UtcNow.Ticks));
        return true;
    }

    /// <summary>Keeps lists correct after DocuMind itself renames, moves or deletes a file or folder.</summary>
    public void PathChanged(string oldPath, string? newPath)
    {
        foreach (var table in new[] { "recents", "favorites" })
        {
            var prefix = oldPath + Path.DirectorySeparatorChar;
            var hits = db.Query($"SELECT path FROM {table}", r => r.GetString(0))
                .Where(p => p.Equals(oldPath, StringComparison.OrdinalIgnoreCase) || p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            foreach (var hit in hits)
            {
                if (newPath is null) db.Execute($"DELETE FROM {table} WHERE path=$p", ("$p", hit));
                else db.Execute($"UPDATE OR REPLACE {table} SET path=$n WHERE path=$p", ("$p", hit), ("$n", newPath + hit[oldPath.Length..]));
            }
        }
    }
}
