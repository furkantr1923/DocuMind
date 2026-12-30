using System.Net.Http;
using System.Security;

namespace DocuMind.Core.Common;

/// <summary>An expected failure whose message is safe to show to the user as is (Turkish).</summary>
public class DocuMindException : Exception
{
    public DocuMindException(string message) : base(message) { }
    public DocuMindException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Raised when a document needs a password, or the given password is wrong.</summary>
public sealed class PasswordRequiredException(bool wrongPassword)
    : DocuMindException(wrongPassword ? "Girilen parola yanlış." : "Bu belge parola ile korunuyor.")
{
    public bool WrongPassword { get; } = wrongPassword;
}

/// <summary>Turns any exception into a short Turkish sentence for the interface.</summary>
public static class ErrorText
{
    public static string Describe(Exception ex) => ex switch
    {
        DocuMindException d => d.Message,
        AggregateException { InnerException: { } inner } => Describe(inner),
        OperationCanceledException => "İşlem iptal edildi.",
        FileNotFoundException => "Dosya bulunamadı. Taşınmış veya silinmiş olabilir.",
        DirectoryNotFoundException => "Klasör bulunamadı.",
        PathTooLongException => "Dosya yolu çok uzun.",
        UnauthorizedAccessException or SecurityException => "Bu konuma erişim izniniz yok ya da dosya salt okunur.",
        IOException io when IsSharingViolation(io) => "Dosya başka bir program tarafından kullanılıyor. Kapatıp yeniden deneyin.",
        IOException io when IsDiskFull(io) => "Diskte yeterli boş alan yok.",
        HttpRequestException => "İnternet bağlantısı kurulamadı. Ağ bağlantınızı kontrol edin.",
        TimeoutException => "İşlem zaman aşımına uğradı.",
        OutOfMemoryException => "Belge bu bilgisayarın belleği için fazla büyük.",
        DllNotFoundException => "Gerekli bir bileşen bulunamadı. DocuMind'ı yeniden kurmayı deneyin.",
        NotSupportedException => "Bu dosya türü ya da özellik desteklenmiyor.",
        InvalidDataException or FormatException => "Dosya bozuk ya da beklenen biçimde değil.",
        _ => "Beklenmeyen bir sorun oluştu. Ayrıntı günlük dosyasına yazıldı."
    };

    private static bool IsSharingViolation(IOException e) => (e.HResult & 0xFFFF) is 32 or 33;
    private static bool IsDiskFull(IOException e) => (e.HResult & 0xFFFF) is 112 or 39;
}
