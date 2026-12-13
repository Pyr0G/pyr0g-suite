using System.Text.Json;
using Hub.Core;

namespace Hub.CatalogTool;

internal static class Checks
{
    public static void Run(Catalog catalog)
    {
        Refresh.Validate(catalog, catalog);
        Tool Get(string id) => catalog.Tools.Single(t => t.Id == id);
        var rufus = Get("rufus");
        var asset = new
        {
            name = "rufus-4.19p.exe", size = 100, digest = "sha256:" + new string('b', 64),
            browser_download_url = "https://github.com/pbatard/rufus/releases/download/v4.19/rufus-4.19p.exe"
        };
        static string Json(bool prerelease, params object[] assets) =>
            JsonSerializer.Serialize(new { tag_name = "v4.19", prerelease, draft = false, assets });
        Require(Feeds.GitHub(rufus, Json(false, asset)).Version == "4.19");
        Reject(() => Feeds.GitHub(rufus, Json(true, asset)));
        Reject(() => Feeds.GitHub(rufus, Json(false, asset, asset)));
        Reject(() => Feeds.GitHub(rufus, Json(false, asset with { digest = "" })));
        Reject(() => Feeds.GitHub(rufus, Json(false, asset with { browser_download_url = "https://invalid.example/tool.exe" })));

        const string disk = "href=\"https://www.cgsecurity.org/Download_and_donate.php/testdisk-";
        var stable = Feeds.Publisher(Get("testdisk"), disk + "7.3-WIP.win64.zip\" " + disk + "7.2.win64.zip\"");
        Require(stable.Version == "7.2");
        Reject(() => Feeds.Publisher(Get("testdisk"), disk + "7.3-WIP.win64.zip\""));
        Reject(() => Feeds.Publisher(Get("revo-uninstaller"),
            "href=\"https://revouninstaller.b-cdn.net/rup556/RevoUninstallerPro_Portable.zip\""));
        Reject(() => Feeds.Publisher(Get("oosu10"), "Build 3.8.2000, href=\"https://other.example/OOSU10.exe\""));
        const string appcast = """
            <rss xmlns:sparkle="http://www.andymatuschak.org/xml-namespaces/sparkle">
             <channel><title>Wireshark Stable Release</title>
               <item><enclosure sparkle:version="4.6.10"/></item>
               <item><enclosure sparkle:version="5.0.0"/></item>
             </channel>
            </rss>
            """;
        Require(Feeds.WiresharkStable(appcast) == "5.0.0");
        Reject(() => Feeds.WiresharkStable(appcast.Replace("5.0.0", "5.0.0rc1")));
        Reject(() => Feeds.WiresharkStable(appcast.Replace("5.0.0", "4.6.10")));
        var changed = catalog.Tools.ToArray();
        changed[0] = changed[0] with { Executables = ["different.exe"] };
        Reject(() => Refresh.Validate(catalog, catalog with { Tools = changed }));
        changed = catalog.Tools.ToArray();
        changed[Array.IndexOf(changed, rufus)] = rufus with
        {
            Releases = [rufus.Releases.Single() with { Sha256 = new string('a', 64) }]
        };
        Reject(() => Refresh.Validate(catalog, catalog with { Tools = changed }));
        Console.WriteLine("Catalog provider and signing-boundary checks passed.");
    }

    private static void Require(bool expected)
    {
        if (!expected) throw new InvalidOperationException("Unexpected release selection.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("An invalid feed or signing candidate was accepted.");
    }
}
