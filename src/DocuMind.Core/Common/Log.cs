using System.Text;

namespace DocuMind.Core.Common;

/// <summary>Small daily log file kept on this computer only. Document content is never written.</summary>
public static class Log
{
    private const int KeepDays = 14;
    private static readonly Lock Gate = new();

    public static void Info(string message) => Write("BİLGİ", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("UYARI", message, ex);
    public static void Error(string message, Exception ex) => Write("HATA", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            var line = new StringBuilder()
                .Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').Append(level).Append("  ").Append(message);
            if (ex is not null) line.AppendLine().Append(ex);
            line.AppendLine();
            lock (Gate)
                File.AppendAllText(Path.Combine(AppPaths.Logs, $"documind-{DateTime.Now:yyyy-MM-dd}.log"), line.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the application down.
        }
    }

    public static void DeleteOldLogs()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(AppPaths.Logs, "documind-*.log"))
                if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-KeepDays))
                    File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
