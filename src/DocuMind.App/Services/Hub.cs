using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using DocuMind.Core.Ai;
using DocuMind.Core.Common;
using DocuMind.Core.Conversion;
using DocuMind.Core.Data;
using DocuMind.Core.Files;
using Microsoft.VisualBasic.FileIO;

namespace DocuMind.App.Services;

/// <summary>Objects that live as long as the application.</summary>
public static class Hub
{
    public static UserStore Store { get; private set; } = null!;
    public static ExternalEngines Engines { get; } = new();
    public static Converter Converter { get; } = new(Engines);
    public static IRecycler Recycler { get; } = new WindowsRecycler();
    private static readonly Lazy<HttpClient> Http = new(() => new HttpClient { Timeout = TimeSpan.FromMinutes(4) });
    private static readonly Lazy<IReadOnlyList<IAiProvider>> Providers = new(() => AiProviders.Create(Http.Value));
    public static IReadOnlyList<IAiProvider> AiProvidersList => Providers.Value;

    public static void Start()
    {
        Store = new UserStore(new Database(AppPaths.Database), new DpapiProtector());
        Engines.Enabled = Store.Engine == EngineChoice.Automatic;
    }

    public static IAiProvider CurrentProvider => AiProvidersList.FirstOrDefault(p => p.Info.Id == Store.AiProvider) ?? AiProvidersList[0];

    public static AiSettings SettingsFor(IAiProvider p) => new(Store.AiKey(p.Info.Id), Store.AiModel(p.Info.Id) ?? p.Info.DefaultModel,
        p.Info.EndpointEditable ? Store.AiEndpoint(p.Info.Id) ?? p.Info.DefaultEndpoint : p.Info.DefaultEndpoint);

    public static bool AiReady => CurrentProvider is var p && (p.Info.NeedsKey ? !string.IsNullOrEmpty(Store.AiKey(p.Info.Id)) : !string.IsNullOrEmpty(SettingsFor(p).Model));
}

/// <summary>Encrypts with a key only this Windows account can use.</summary>
internal sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "DocuMind.v1"u8.ToArray();
    public string Protect(string plain) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

    public string? Unprotect(string cipher)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(cipher), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            Log.Warn("Kayıtlı API anahtarı bu Windows hesabıyla çözülemedi.");
            return null;
        }
    }
}

internal sealed class WindowsRecycler : IRecycler
{
    public void Recycle(string path)
    {
        if (Directory.Exists(path)) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else if (File.Exists(path)) FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else throw new FileNotFoundException("", path);
    }
}
