using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocuMind.Core.Common;

namespace DocuMind.Core.Ai;

/// <summary>What the user needs to know about a service before using it.</summary>
/// <param name="MaxChars">Characters sent per request, chosen to fit the free allowance.</param>
public sealed record AiProviderInfo(string Id, string Name, string DefaultModel, string DefaultEndpoint, int MaxChars,
    bool NeedsKey, bool EndpointEditable, string KeyPage, string Terms, bool IsLocal = false);

public sealed record AiSettings(string? ApiKey, string Model, string Endpoint);

public interface IAiProvider
{
    AiProviderInfo Info { get; }
    Task<string> CompleteAsync(string system, string user, AiSettings settings, CancellationToken ct);
    Task<IReadOnlyList<string>> ListModelsAsync(AiSettings settings, CancellationToken ct);
}

/// <summary>The service asked us to slow down.</summary>
public sealed class RateLimitException(string message, TimeSpan? retryAfter) : DocuMindException(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public static class AiProviders
{
    public static IReadOnlyList<IAiProvider> Create(HttpClient http) =>
    [
        new GeminiProvider(http, new("gemini", "Google Gemini", "gemini-3.5-flash", "https://generativelanguage.googleapis.com/v1beta", 300_000,
            true, false, "https://aistudio.google.com/apikey",
            "Ücretsiz kullanım için Google hesabı ve anahtar gerekir; kredi kartı istemez. Dakikalık ve günlük istek sınırı vardır. "
            + "Google, ücretsiz katmanda gönderilen içeriği ürünlerini geliştirmek için kullanabilir; gizli belge göndermeyin.")),
        new OpenAiCompatibleProvider(http, new("groq", "Groq", "openai/gpt-oss-120b", "https://api.groq.com/openai/v1", 14_000,
            true, false, "https://console.groq.com/keys",
            "Ücretsiz hesap ve anahtar gerekir. Dakikada yaklaşık 8.000 belirteç sınırı olduğu için uzun belgeler parçalar hâlinde ve yavaş işlenir.")),
        new OpenAiCompatibleProvider(http, new("openrouter", "OpenRouter", "openrouter/free", "https://openrouter.ai/api/v1", 60_000,
            true, false, "https://openrouter.ai/keys",
            "Ücretsiz hesap ve anahtar gerekir. Ücretsiz modellerde dakikada 20, günde 50 istek sınırı vardır. "
            + "“openrouter/free” isteği o an uygun olan ücretsiz bir modele yönlendirir; modelin veri politikası sağlayıcıya göre değişir.")),
        new OpenAiCompatibleProvider(http, new("custom", "Özel sunucu (OpenAI uyumlu)", "", "http://localhost:11434/v1", 12_000,
            false, true, "https://ollama.com",
            "Kendi bilgisayarınızdaki Ollama, LM Studio gibi bir sunucuyu ya da OpenAI uyumlu başka bir adresi kullanır. "
            + "Adres bu bilgisayardaysa belge dışarı çıkmaz.", true))
    ];

    public static bool StaysOnThisComputer(string endpoint) => Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && u.IsLoopback;

    internal static Uri Endpoint(string endpoint, string path)
    {
        if (!Uri.TryCreate(endpoint.TrimEnd('/') + "/" + path, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new DocuMindException("Sunucu adresi geçersiz. Örnek: http://localhost:11434/v1");
        if (uri.Scheme == "http" && !uri.IsLoopback)
            throw new DocuMindException("Güvenliğiniz için bu bilgisayar dışındaki adresler https ile başlamalıdır.");
        return uri;
    }

    internal static async Task<JsonNode> SendAsync(HttpClient http, HttpRequestMessage request, string name, CancellationToken ct)
    {
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct).ConfigureAwait(false); }
        catch (HttpRequestException e)
        {
            throw new DocuMindException(request.RequestUri!.IsLoopback
                ? "Yerel yapay zekâ sunucusuna bağlanılamadı. Programın (ör. Ollama) çalıştığından emin olun."
                : "İnternet bağlantısı kurulamadı ya da servis yanıt vermiyor.", e);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new DocuMindException($"{name} zamanında yanıt vermedi. Biraz sonra yeniden deneyin."); }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                try { return JsonNode.Parse(body) ?? throw new JsonException(); }
                catch (JsonException e) { throw new DocuMindException($"{name} beklenmeyen bir yanıt verdi.", e); }
            }
            var detail = Detail(body);
            Log.Warn($"{name} HTTP {(int)response.StatusCode}: {detail}");
            var wait = response.Headers.RetryAfter?.Delta;
            throw response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => new RateLimitException($"{name} ücretsiz kullanım sınırına ulaşıldı. Bir süre bekleyin ya da başka bir sağlayıcı seçin.", wait),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new DocuMindException($"{name} API anahtarını kabul etmedi. Ayarlar bölümünden anahtarı kontrol edin."),
                HttpStatusCode.BadRequest when detail.Contains("API key", StringComparison.OrdinalIgnoreCase) => new DocuMindException($"{name} API anahtarını kabul etmedi. Ayarlar bölümünden anahtarı kontrol edin."),
                HttpStatusCode.NotFound => new DocuMindException("Seçilen model bulunamadı. Ayarlar'da “Modelleri getir” ile güncel bir model seçin."),
                HttpStatusCode.PaymentRequired => new DocuMindException($"{name} bu istek için ücret istiyor. DocuMind ücretli istek göndermez; ücretsiz bir model seçin."),
                HttpStatusCode.RequestEntityTooLarge => new DocuMindException("Belge bu servis için çok uzun. Başka bir sağlayıcı deneyin."),
                >= HttpStatusCode.InternalServerError => new DocuMindException($"{name} şu anda hizmet veremiyor. Biraz sonra yeniden deneyin."),
                _ => new DocuMindException($"{name} isteği reddetti (HTTP {(int)response.StatusCode}). {detail}".Trim())
            };
        }
    }

    private static string Detail(string body)
    {
        try
        {
            var error = JsonNode.Parse(body)?["error"];
            var text = error is JsonValue v ? v.ToString() : error?["message"]?.ToString() ?? "";
            return text.Length > 200 ? text[..200] + "…" : text;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return ""; }
    }

    internal static string RequireKey(AiProviderInfo info, AiSettings s)
        => !string.IsNullOrWhiteSpace(s.ApiKey) ? s.ApiKey
            : info.NeedsKey ? throw new DocuMindException($"{info.Name} için API anahtarı girilmemiş. Ayarlar → Yapay zekâ bölümünden ücretsiz anahtarınızı ekleyin.") : "";
}

public sealed class GeminiProvider(HttpClient http, AiProviderInfo info) : IAiProvider
{
    public AiProviderInfo Info => info;

    public async Task<string> CompleteAsync(string system, string user, AiSettings s, CancellationToken ct)
    {
        var key = AiProviders.RequireKey(info, s);
        using var request = new HttpRequestMessage(HttpMethod.Post, AiProviders.Endpoint(s.Endpoint, $"models/{Uri.EscapeDataString(s.Model)}:generateContent"));
        request.Headers.Add("x-goog-api-key", key); // in a header, never in the address
        request.Content = JsonContent.Create(new
        {
            systemInstruction = new { parts = new[] { new { text = system } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = user } } } },
            generationConfig = new { temperature = 0.2 }
        });
        var json = await AiProviders.SendAsync(http, request, info.Name, ct).ConfigureAwait(false);
        var parts = json["candidates"]?[0]?["content"]?["parts"]?.AsArray();
        var text = parts is null ? "" : string.Concat(parts.Where(p => p?["thought"]?.GetValue<bool>() != true).Select(p => p?["text"]?.ToString()));
        if (text.Trim().Length > 0) return text.Trim();
        throw new DocuMindException(json["promptFeedback"]?["blockReason"] is not null
            ? "Gemini bu belgeyi içerik kuralları nedeniyle işlemedi." : "Gemini boş yanıt verdi. Yeniden deneyin ya da başka bir model seçin.");
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(AiSettings s, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, AiProviders.Endpoint(s.Endpoint, "models?pageSize=200"));
        request.Headers.Add("x-goog-api-key", AiProviders.RequireKey(info, s));
        var json = await AiProviders.SendAsync(http, request, info.Name, ct).ConfigureAwait(false);
        return (json["models"]?.AsArray() ?? [])
            .Where(m => m?["supportedGenerationMethods"]?.AsArray().Any(x => x?.ToString() == "generateContent") == true)
            .Select(m => m!["name"]!.ToString().Replace("models/", ""))
            .Where(n => n.StartsWith("gemini") && !new[] { "image", "tts", "live", "audio", "embedding", "robotics", "computer-use" }.Any(n.Contains))
            .Order().ToList();
    }
}

/// <summary>Groq, OpenRouter, Ollama, LM Studio and any other server that speaks the chat/completions protocol.</summary>
public sealed class OpenAiCompatibleProvider(HttpClient http, AiProviderInfo info) : IAiProvider
{
    public AiProviderInfo Info => info;

    public async Task<string> CompleteAsync(string system, string user, AiSettings s, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.Model)) throw new DocuMindException("Model seçilmemiş. Ayarlar'da “Modelleri getir” ile bir model seçin.");
        using var request = Request(HttpMethod.Post, "chat/completions", s);
        request.Content = JsonContent.Create(new
        {
            model = s.Model,
            temperature = 0.2,
            messages = new object[] { new { role = "system", content = system }, new { role = "user", content = user } }
        });
        var json = await AiProviders.SendAsync(http, request, info.Name, ct).ConfigureAwait(false);
        var text = json["choices"]?[0]?["message"]?["content"]?.ToString() ?? "";
        var end = text.IndexOf("</think>", StringComparison.Ordinal); // reasoning some local models print
        if (end >= 0) text = text[(end + 8)..];
        return text.Trim().Length > 0 ? text.Trim() : throw new DocuMindException($"{info.Name} boş yanıt verdi. Yeniden deneyin ya da başka bir model seçin.");
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(AiSettings s, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, "models", s);
        var json = await AiProviders.SendAsync(http, request, info.Name, ct).ConfigureAwait(false);
        var ids = (json["data"]?.AsArray() ?? []).Select(m => m?["id"]?.ToString()).OfType<string>();
        if (info.Id == "openrouter") ids = ids.Where(i => i.EndsWith(":free")).Prepend("openrouter/free"); // free models only
        if (info.Id == "groq") ids = ids.Where(i => !new[] { "whisper", "tts", "guard", "orpheus" }.Any(i.Contains));
        return ids.Distinct().ToList();
    }

    private HttpRequestMessage Request(HttpMethod method, string path, AiSettings s)
    {
        var key = AiProviders.RequireKey(info, s);
        var request = new HttpRequestMessage(method, AiProviders.Endpoint(s.Endpoint, path));
        if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }
}
