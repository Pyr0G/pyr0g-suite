using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Hub.Core;

namespace Hub.CatalogTool;

internal sealed record Artifact(string Version, string Url, string? Hash = null, long? Size = null,
    string? NestedInstaller = null);

// Only the CI job contacts vendor pages. Desktop clients receive the signed URL and digest.
internal sealed class Feeds(HttpClient client)
{
    internal sealed record Repository(string Name, string TagPrefix, string Asset);
    internal static readonly Dictionary<string, Repository> Repositories = new()
    {
        ["fancontrol"] = new("Rem0o/FanControl.Releases", "V", "FanControl_{v}_net_10_0_Installer.exe"),
        ["nvidia-profile-inspector"] = new("Orbmu2k/nvidiaProfileInspector", "v", "nvidiaProfileInspector.zip"),
        ["presentmon"] = new("GameTechDev/PresentMon", "v", "PresentMon-v{v}.msi"),
        ["rufus"] = new("pbatard/rufus", "v", "rufus-{v}p.exe"),
        ["ventoy"] = new("ventoy/Ventoy", "v", "ventoy-{v}-windows.zip")
    };

    // The URL templates remain in trusted code. A scraped link never determines a new host or path.
    internal static string Url(Tool tool, string version)
    {
        if (!Regex.IsMatch(version, @"^\d+(?:\.\d+){0,3}$", RegexOptions.CultureInvariant)
            && !(tool.Feed == "sysinternals" && DateOnly.TryParseExact(version, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            throw new InvalidDataException("Expected a stable version.");
        string compact = version.Replace(".", "");
        if (tool.Feed == "github")
        {
            var repo = Repositories[tool.Id];
            var file = repo.Asset.Replace("{v}", version);
            return $"https://github.com/{repo.Name}/releases/download/{repo.TagPrefix}{version}/{file}";
        }
        return tool.Feed switch
        {
            "ddu" => $"https://download.wagnardsoft.com/DDU/DDU%20v{version}_setup.exe",
            "evga" => $"https://www.evga.com/filescdn/software/EVGA_Precision_X1_{version}.zip",
            "hwinfo" => $"https://www.sac.sk/download/utildiag/hwi_{compact}.zip",
            "oosu10" => "https://dl5.oo-software.com/files/ooshutup10/OOSU10.exe",
            "revo-registry-cleaner" => $"https://revoregcleaner.b-cdn.net/rrc{compact}/RRC_FreePortable.zip",
            "revo-uninstaller" => $"https://revouninstaller.b-cdn.net/ruf{compact}/RevoUninstaller_Portable.zip",
            "sysinternals" => "https://download.sysinternals.com/files/SysinternalsSuite.zip",
            "testdisk" => $"https://www.cgsecurity.org/testdisk-{version}.win64.zip",
            "wireshark" => $"https://2.na.dl.wireshark.org/win64/all-versions/WiresharkPortable64_{version}.paf.exe",
            _ => throw new InvalidDataException($"No provider for {tool.Feed}.")
        };
    }

    internal static Artifact GitHub(Tool tool, string json)
    {
        var repo = Repositories[tool.Id];
        using var doc = JsonDocument.Parse(json);
        var release = doc.RootElement;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            !tag.StartsWith(repo.TagPrefix, StringComparison.Ordinal))
            throw new InvalidDataException("Not a stable release.");
        var version = tag[repo.TagPrefix.Length..];
        var url = Url(tool, version);
        var matches = release.GetProperty("assets").EnumerateArray().Where(a =>
            a.GetProperty("name").GetString() == repo.Asset.Replace("{v}", version)).ToArray();
        if (matches.Length != 1 || matches[0].GetProperty("browser_download_url").GetString() != url)
            throw new InvalidDataException("Expected exactly one matching release asset at its approved URL.");
        var digest = matches[0].GetProperty("digest").GetString() ?? "";
        if (!Regex.IsMatch(digest, "^sha256:[a-fA-F0-9]{64}$"))
            throw new InvalidDataException("GitHub did not provide a SHA-256 digest.");
        return new(version, url, digest[7..], matches[0].GetProperty("size").GetInt64());
    }

    private static string[] Values(string text, string pattern) =>
        Regex.Matches(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2))
            .Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();

    private static string One(string text, string pattern)
    {
        var values = Values(text, pattern);
        return values.Length == 1 ? values[0] :
            throw new InvalidDataException("Missing or ambiguous release metadata. Review the upstream source.");
    }

    private static string Latest(string text, string pattern) =>
        Values(text, pattern).OrderByDescending(Version.Parse).FirstOrDefault()
            ?? throw new InvalidDataException("No stable release in the publisher's version list.");

    // Wireshark also lists the previous stable branch. The appcast points at a setup EXE,
    // so only use it for the version. The PortableApps digest comes from SIGNATURES below.
    internal static string WiresharkStable(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1024 * 1024
        });
        var channel = XElement.Load(reader).Elements("channel").Single();
        if (channel.Element("title")?.Value != "Wireshark Stable Release")
            throw new InvalidDataException("Unexpected Wireshark release channel.");
        XNamespace sparkle = "http://www.andymatuschak.org/xml-namespaces/sparkle";
        var versions = channel.Elements("item")
            .Select(i => (string?)i.Elements("enclosure").Single().Attribute(sparkle + "version") ?? "")
            .ToArray();
        if (versions.Length == 0 || versions.Distinct().Count() != versions.Length ||
            versions.Any(v => !Regex.IsMatch(v, @"^\d+\.\d+\.\d+$")))
            throw new InvalidDataException("Ambiguous Wireshark appcast.");
        return versions.OrderByDescending(Version.Parse).First();
    }

    internal static Artifact Publisher(Tool tool, string page)
    {
        var version = tool.Feed switch
        {
            "ddu" => Latest(page, @"Download Display Driver Uninstaller \(DDU\) (\d+\.\d+\.\d+\.\d+)</a>"),
            "evga" => One(page, @"href=""/filescdn/software/EVGA_Precision_X1_(\d+\.\d+\.\d+\.\d+)\.zip"""),
            "hwinfo" => Regex.Replace(One(page, @"href=""https://www\.sac\.sk/download/utildiag/hwi_(\d{3,4})\.zip"""), @"(\d{2})$", ".$1"),
            "oosu10" => One(page, @"\bBuild (\d+\.\d+\.\d+),"),
            "revo-registry-cleaner" => string.Join('.', One(page,
                @"href=""https://revoregcleaner\.b-cdn\.net/rrc(\d{3})/RRC_FreePortable\.zip""").ToCharArray()),
            "revo-uninstaller" => string.Join('.', One(page,
                @"href=""https://revouninstaller\.b-cdn\.net/ruf(\d{3})/RevoUninstaller_Portable\.zip""").ToCharArray()),
            "sysinternals" => DateOnly.ParseExact(One(page, @"Updated: ([A-Za-z]+ \d{1,2}, \d{4})</p>"),
                "MMMM d, yyyy", CultureInfo.InvariantCulture).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "testdisk" => Latest(page, @"href=""https://www\.cgsecurity\.org/Download_and_donate\.php/testdisk-(\d+\.\d+)\.win64\.zip"""),
            "wireshark" => One(page, @">\s*Stable Release:\s*(\d+\.\d+\.\d+)<"),
            _ => throw new InvalidDataException($"Unknown feed {tool.Feed}.")
        };
        var url = Url(tool, version);
        if (tool.Feed is "oosu10" or "sysinternals" && !page.Contains($"href=\"{url}\"", StringComparison.Ordinal))
            throw new InvalidDataException("Official download link changed.");
        if (tool.Feed == "wireshark" && !page.Contains($"/win64/WiresharkPortable64_{version}.paf.exe\"", StringComparison.Ordinal))
            throw new InvalidDataException("Missing Windows x64 PortableApps package.");
        return new(version, url, NestedInstaller: tool.Feed == "evga" ? $"EVGA Precision X1_{version}.exe" : null);
    }

    public async Task<Artifact> ResolveAsync(Tool tool, CancellationToken token)
    {
        if (tool.Feed == "github")
            return GitHub(tool, await client.GetStringAsync(
                $"https://api.github.com/repos/{Repositories[tool.Id].Name}/releases/latest", token));

        // SAC is the publisher-listed mirror. Only the non-beta portable ZIP is eligible.
        var metadataUrl = tool.Feed == "hwinfo" ? "https://www.sac.sk/files.php?d=13&l=H" : tool.Website;
        var item = Publisher(tool, await client.GetStringAsync(metadataUrl, token));
        if (tool.Feed == "wireshark")
        {
            var appcast = await client.GetStringAsync(
                "https://www.wireshark.org/update/0/Wireshark/0.0.0/Windows/x86-64/en-US/stable.xml", token);
            if (WiresharkStable(appcast) != item.Version)
                throw new InvalidDataException("Wireshark appcast and portable download versions disagree.");
            var hashes = await client.GetStringAsync(
                $"https://www.wireshark.org/download/SIGNATURES-{item.Version}.txt", token);
            var file = Regex.Escape(Path.GetFileName(item.Url));
            return item with { Hash = One(hashes, @"SHA256\(" + file + @"\)=([a-fA-F0-9]{64})\b") };
        }
        if (tool.Feed == "testdisk")
        {
            // The unversioned package can refer to a WIP build. Require the exact stable WinGet manifest.
            var manifest = await client.GetStringAsync(
                $"https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/c/CGSecurity/TestDisk/{item.Version}/CGSecurity.TestDisk.installer.yaml",
                token);
            return item with { Hash = One(manifest, "InstallerUrl: " + Regex.Escape(item.Url) +
                @"\r?\n\s+InstallerSha256: ([a-fA-F0-9]{64})\b") };
        }
        return item;
    }
}
