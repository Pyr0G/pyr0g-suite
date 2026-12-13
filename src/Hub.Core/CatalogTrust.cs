using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Hub.Core;

public static partial class CatalogTrust
{
    private sealed record Envelope(byte[] Payload, byte[] Signature);

    public static Catalog LoadFolder(string folder)
    {
        var tools = Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal)
            .Select(path => JsonSerializer.Deserialize<Tool>(File.ReadAllBytes(path), HubJson.Options)
                ?? throw new InvalidDataException($"Empty definition in {Path.GetFileName(path)}")).ToArray();
        var catalog = new Catalog(0, tools);
        Validate(catalog);
        return catalog;
    }

    public static string Sign(Catalog catalog, string privateKeyPem)
    {
        Validate(catalog);
        using var key = ECDsa.Create();
        key.ImportFromPem(privateKeyPem);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(catalog, HubJson.Options);
        return JsonSerializer.Serialize(new Envelope(data, key.SignData(data, HashAlgorithmName.SHA256)), HubJson.Options);
    }

    public static Catalog Verify(string envelope, string publicKeyPem)
    {
        var signed = JsonSerializer.Deserialize<Envelope>(envelope, HubJson.Options)
            ?? throw new InvalidDataException("Empty catalog.");
        using var key = ECDsa.Create();
        key.ImportFromPem(publicKeyPem);
        if (signed.Payload is null || signed.Signature is null ||
            !key.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256))
            throw new CryptographicException("Invalid catalog signature.");
        var catalog = JsonSerializer.Deserialize<Catalog>(signed.Payload, HubJson.Options)
            ?? throw new InvalidDataException("Empty signed payload.");
        Validate(catalog);
        return catalog;
    }

    public static void Validate(Catalog catalog)
    {
        if (catalog.Revision < 0 || catalog.Tools is not { Length: > 0 and <= 2000 })
            throw new InvalidDataException("Invalid catalog version or size.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Tool t in catalog.Tools)
        {
            void Check(bool valid, string field)
            {
                if (!valid) throw new InvalidDataException($"Invalid {field} in definition '{t.Id}'.");
            }

            Check(t.Id is not null && Identifier().IsMatch(t.Id) && ids.Add(t.Id), "or duplicate identifier");
            Check(!string.IsNullOrWhiteSpace(t.Name) && !string.IsNullOrWhiteSpace(t.Category)
                  && !string.IsNullOrWhiteSpace(t.Description), "display text");
            Check(IsWeb(t.Website), "website");
            Check(t.Executables is {Length: > 0} && t.Executables.All(SafeExe), "executable");
            Check(t.InstallerFile is null || SafeExe(t.InstallerFile) ||
                (t.InstallerFile.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) && SafeExe(t.InstallerFile + ".exe")), "installer");
            Check(t.WinGetId is null || PackageId().IsMatch(t.WinGetId), "package ID");
            Check(t.WinGetId is not ("RevoUninstaller.RevoUninstallerPro" or "OO-Software.ShutUp10.Premium"), "paid edition");
            Check(t.Hosts.All(h => Uri.CheckHostName(h) == UriHostNameType.Dns && !h.Contains('*')), "allowed hosts");
            Check(t.Format != PackageFormat.Manual || (t.Releases.Length == 0 && t.WinGetId is null), "manual source");
            foreach (var r in t.Releases)
            {
                Check(r.Source is SourceKind.GitHub or SourceKind.Publisher, "release type");
                Check(VersionOrder.Compare(r.Version, "0") is > 0, "stable version");
                Check(IsWeb(r.Url) && t.Hosts.Contains(new Uri(r.Url!).IdnHost, StringComparer.OrdinalIgnoreCase), "download URL");
                Check(r.Sha256 is {Length: 64} && r.Sha256.All(Uri.IsHexDigit), "SHA-256");
                Check(r.Size is null or > 0, "size");
            }
        }
    }

    private static bool IsWeb(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var u)
        && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && u.UserInfo.Length == 0 && u.HostNameType == UriHostNameType.Dns;
    private static bool SafeExe(string name) => !string.IsNullOrWhiteSpace(name) &&
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '|', '<', '>', '\0']) < 0;

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9_-]{0,80}$")]
    private static partial Regex Identifier();
    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9._+-]{0,128}$")]
    private static partial Regex PackageId();
}
