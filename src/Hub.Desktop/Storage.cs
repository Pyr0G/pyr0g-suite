using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Net.Http;
using Hub.Core;

namespace Hub.Desktop;

public static class Brand
{
    private static readonly Assembly Assembly = typeof(Brand).Assembly;
    public static string Name => Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    public static string Version => Assembly.GetName().Version!.ToString(3);
    public static string Repository => Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(x => x.Key == "Repository").Value!;
    public static string PublicKey
    {
        get
        {
            using var reader = new StreamReader(Assembly.GetManifestResourceStream("CatalogKey")!);
            return reader.ReadToEnd();
        }
    }
}

public sealed class Storage(string root)
{
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pyr0G", "UtilityHub");
    public string Portables => Path.Combine(root, "Apps");
    private string SettingsPath => Path.Combine(root, "settings.json");
    private string CatalogPath => Path.Combine(root, "catalog.json");
    private readonly string _key = Brand.PublicKey;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 4_000_000 };

    public Preferences Read()
    {
        if (!File.Exists(SettingsPath)) return new();
        try
        {
            var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(SettingsPath), HubJson.Options);
            return p is { Locations: not null, Skipped: not null } ? p : new();
        }
        catch (JsonException) { return new(); }
    }

    public void Save(Preferences p) => AtomicFile.Write(SettingsPath, JsonSerializer.Serialize(p, HubJson.Options));

    public Catalog ReadCatalog()
    {
        if (File.Exists(CatalogPath))
        {
            try { return CatalogTrust.Verify(File.ReadAllText(CatalogPath), _key); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
        }
        return CatalogTrust.LoadFolder(Path.Combine(AppContext.BaseDirectory, "catalog"));
    }

    public async Task<Catalog?> FetchCatalogAsync(long currentRevision, CancellationToken token)
    {
        string envelope = await Client.GetStringAsync(Brand.Repository + "/releases/download/catalog/catalog.json", token);
        Catalog candidate = CatalogTrust.Verify(envelope, _key);
        if (candidate.Revision <= currentRevision) return null;
        AtomicFile.Write(CatalogPath, envelope);
        return candidate;
    }
}
