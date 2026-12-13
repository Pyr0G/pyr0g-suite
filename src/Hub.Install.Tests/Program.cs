using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Hub.Core;
using Hub.Install;

// The default run is offline and synthetic. Even the optional cache check intercepts all process starts.
using var fixture = new Fixture();
await fixture.Downloads();
await fixture.Portables();
await fixture.UnsafePackages();
await fixture.Wizards();
await fixture.Locks();
if (args is ["--cache", var cache])
    await fixture.CheckPackages(cache);
else if (args is ["--online"])
    await fixture.CheckPackages(null);
else if (args is [var signedFile, var publisher])
{
    Authenticode.Check(Path.GetFullPath(signedFile), publisher);
    await Fixture.Reject<InvalidDataException>(() => Task.Run(() => Authenticode.Check(signedFile, "Unrelated publisher")));
    Console.WriteLine("Passed Windows publisher verification and signer mismatch.");
}
Console.WriteLine("All installer tests passed.");

sealed class Fixture : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("Hub tests ").FullName;
    private readonly byte[] exe = File.ReadAllBytes(Environment.ProcessPath!);
    private readonly HttpClient http;
    private readonly StubServer server = new();
    private readonly ProgressLog log = new();
    private readonly Installer installer;
    private readonly Tool app = new()
    {
        Id = "demo", Name = "Demo", Category = "Test", Description = "test", Format = PackageFormat.PortableExe,
        Website = "https://example.test", Hosts = ["example.test", "cdn.example.test"], WinGetId = "Demo.Demo",
        Executables = ["Demo.exe", "Demo32.exe"]
    };
    private readonly List<ProcessStartInfo> starts = [];
    private Func<ProcessStartInfo, int> onSetup = _ => throw new Exception("Unexpected setup launch");
    private const string Url = "https://example.test/download";

    public Fixture()
    {
        http = new HttpClient(server);
        installer = new Installer(root, http, info =>
        {
            starts.Add(info);
            return Task.FromResult(onSetup(info));
        });
    }

    public void Dispose()
    {
        http.Dispose();
        Directory.Delete(root, true);
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    internal static async Task Reject<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static Release Direct(byte[] bytes, string url = Url) =>
        new("1.0", SourceKind.Publisher, url, Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);

    private Task<LocalInstall?> Download(Tool tool, Release release) =>
        installer.InstallAsync(tool, release, null, log, default);

    private Task<LocalInstall?> WinGet(Tool tool, byte[] bytes, string version = "1") =>
        installer.InstallAsync(tool, new(version, SourceKind.WinGet), async directory =>
        {
            var file = Path.Combine(directory, "Demo-v1.exe");
            await File.WriteAllBytesAsync(file, bytes);
            return file;
        }, log, default);

    private static byte[] Zip(params (string Name, byte[] Data, int Attributes)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var (name, data, attributes) in entries)
            {
                var entry = archive.CreateEntry(name);
                entry.ExternalAttributes = attributes;
                using var stream = entry.Open();
                stream.Write(data);
            }
        }
        return buffer.ToArray();
    }

    public async Task Downloads()
    {
        Release release = Direct(exe);
        foreach (var url in new[] { "https://example.test.evil.test/", "http://example.test/",
            "https://user@example.test/", "https://example.test:4444/", "file:///C:/test" })
            await Reject<InvalidDataException>(() => Download(app, release with { Url = url }));
        await Reject<InvalidDataException>(() => Download(app, release with { Sha256 = null }));
        Check(server.Calls.Count == 0, "Invalid source made an HTTP request.");
        server.Reply = _ => Redirect("https://other.invalid/file");
        await Reject<InvalidDataException>(() => Download(app, release));
        Check(server.Calls.Count == 1, "Followed an unapproved redirect.");
        server.Reply = _ => Redirect("/loop");
        await Reject<InvalidDataException>(() => Download(app, release));
        server.Reply = uri => uri.Host == "example.test" ? Redirect("https://cdn.example.test/latest") : Body(exe);
        await Reject<InvalidDataException>(() => Download(app, release with { Size = exe.Length + 1 }));
        await Reject<InvalidDataException>(() => Download(app, release with { Sha256 = new string('0', 64) }));
        Check(installer.Find(app) is null, "Invalid download was published.");
        var local = await Download(app, release with { Source = SourceKind.GitHub });
        Check(local is { Version: "1.0", Managed: true } && File.Exists(local.Path), "Direct install failed.");
        Check(log.Events.Any(p => p.Percent == 100), "Missing download progress.");
        Check(new Installer(root).Find(app) == local, "Could not rediscover the managed program.");
        Check(!Directory.EnumerateDirectories(Path.Combine(root, app.Id), ".work-*").Any(), "Staging leaked.");
        Console.WriteLine("Passed HTTPS, host, redirect, digest, size, staging and discovery tests.");
    }

    public async Task Portables()
    {
        string original = installer.Find(app)!.Path!;
        File.WriteAllText(Path.ChangeExtension(original, "ini"), "user settings");
        File.WriteAllText(Path.ChangeExtension(original, "dll"), "stale code");
        var next = (await WinGet(app, exe, "2"))!;
        Check(Path.GetFileName(next.Path) == "Demo.exe" && original != next.Path && File.Exists(original), "Invalid generation.");
        Check(File.ReadAllText(Path.ChangeExtension(next.Path!, "ini")) == "user settings", "Lost settings.");
        Check(!File.Exists(Path.ChangeExtension(next.Path!, "dll")), "Carried over stale DLL.");
        await Reject<InvalidOperationException>(() => WinGet(app, exe, "1"));
        if (OperatingSystem.IsWindows())
        {
            using var guard = File.OpenRead(Path.Combine(root, app.Id, "current.json"));
            try
            {
                await WinGet(app, exe, "3");
                throw new Exception("Replaced a locked receipt.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Check(installer.Find(app) == next, "Failed receipt publish displaced working install.");
        }
        await WinGet(app, exe, "3");
        Check(!File.Exists(original) && File.Exists(next.Path), "Unexpected backup retention.");
        var tool = app with { Id = "zip", Format = PackageFormat.PortableZip };
        var package = Zip(("demo-v1/x64/Demo.exe", exe, 0), ("demo-v1/Demo.exe", exe, 0), ("Demo32.exe", exe, 0),
            ("demo-v1/lang/english.ini", [1], 0), ("demo-v1/Demo.cfg", [1], 0), ("demo-v1/obsolete.xml", [1], 0));
        var zipped = (await WinGet(tool, package))!;
        Check(Path.GetFileName(Path.GetDirectoryName(zipped.Path)) == "demo-v1", "Wrong nested executable.");
        File.WriteAllText(Path.ChangeExtension(zipped.Path!, "cfg"), "preferences");
        var update = await WinGet(tool, Zip(("v2/Demo.exe", exe, 0), ("v2/Demo.cfg", [2], 0),
            ("v2/lang/english.ini", [2], 0)), "2");
        Check(File.ReadAllText(Path.ChangeExtension(update!.Path!, "cfg")) == "preferences", "Failed to migrate ZIP settings.");
        var updatedFolder = Path.GetDirectoryName(update.Path!)!;
        Check(File.ReadAllBytes(Path.Combine(updatedFolder, "lang", "english.ini"))[0] == 2, "Overwrote updated resources.");
        Check(!File.Exists(Path.Combine(updatedFolder, "obsolete.xml")), "Restored a removed publisher default.");
        await Reject<InvalidDataException>(() => WinGet(tool, Zip(("SomethingElse.exe", exe, 0)), "3"));
        await Reject<InvalidDataException>(() => WinGet(tool, Zip(("a/Demo.exe", exe, 0), ("b/Demo.exe", exe, 0)), "3"));
        Check(installer.Find(tool) == update, "Invalid replacement hid a working version.");
        Console.WriteLine("Passed WinGet handoff, portable ZIP selection, setting migration, rollback and backup tests.");
    }

    public async Task UnsafePackages()
    {
        Tool zip = app with { Id = "reject", Format = PackageFormat.PortableZip };
        foreach (var entry in new[] { "../bad", @"..\bad", @"C:\bad", @"\\host\share\bad", "/bad",
            "bad:stream", "dir/../bad", "dir/bad.", "aux.txt", "com1", "bad /file", "dir//file" })
            await Reject<InvalidDataException>(() => WinGet(zip, Zip(("Demo.exe", exe, 0), (entry, [1], 0))));
        await Reject<InvalidDataException>(() => WinGet(zip, Zip(("Demo.exe", exe, 0), ("link", [1], unchecked((int)0xA0000000)))));
        await Reject<InvalidDataException>(() => WinGet(zip, Zip(("Demo.exe", exe, 0), ("link", [1], 1024))));
        await Reject<BadImageFormatException>(() => WinGet(zip, Zip(("Demo.exe", [1, 2, 3], 0))));
        await Reject<InvalidDataException>(() => installer.InstallAsync(zip, new("1", SourceKind.WinGet),
            _ => Task.FromResult(Environment.ProcessPath!), log, default));
        await Reject<InvalidDataException>(() => WinGet(zip with { Id = "../bad" }, exe));
        if (OperatingSystem.IsWindows())
            await Reject<InvalidDataException>(() => WinGet(app with { Id = "signature", Publisher = "Never Matches" }, exe));
        Check(installer.Find(zip) is null, "Published a rejected package.");
        var receipt = Path.Combine(root, app.Id, "current.json");
        File.WriteAllText(receipt, File.ReadAllText(receipt).Replace("Demo.exe", "../../Demo.exe"));
        Check(installer.Find(app) is null, "Followed an unsafe receipt.");
        File.WriteAllText(receipt, "{");
        Check(installer.Find(app) is null, "Accepted a corrupt receipt.");
        Console.WriteLine("Passed traversal, symlink, executable, receipt and out-of-stage rejection tests.");
    }

    public async Task Wizards()
    {
        Check(starts.Count == 0, "A portable install unexpectedly launched setup.");
        var wizard = app with { Id = "wizard", Format = PackageFormat.Installer };
        server.Reply = _ => Body(exe);
        onSetup = _ => 0;
        Check(await Download(wizard, Direct(exe)) is null && starts[^1].FileName.EndsWith(".exe"), "Unexpected EXE setup.");
        Check(log.Events[^1].CanCancel == false, "Cannot cancel an external wizard in flight.");
        onSetup = _ => 3010;
        await Reject<InvalidDataException>(() => Download(wizard, Direct(exe, Url + ".msi")));
        byte[] msi = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        server.Reply = _ => Body(msi);
        await Download(wizard, Direct(msi, Url + ".msi?query=1"));
        Check(starts[^1].FileName.EndsWith("msiexec.exe") && starts[^1].ArgumentList[1].EndsWith(".msi"), "Bad MSI invocation.");
        server.Reply = _ => Body(exe);
        onSetup = _ => 1602;
        await Reject<OperationCanceledException>(() => Download(wizard, Direct(exe)));
        onSetup = _ => 42;
        await Reject<InvalidOperationException>(() => Download(wizard, Direct(exe)));
        var bundle = wizard with { Format = PackageFormat.InstallerZip, InstallerFile = "Setup.exe" };
        onSetup = _ => 0;
        await WinGet(bundle, Zip(("sub/Setup.exe", exe, 0), ("unrelated.exe", exe, 0)));
        Check(Path.GetFileName(starts[^1].FileName) == "Setup.exe", "Wrong setup selected.");
        await Reject<InvalidDataException>(() => WinGet(bundle, Zip(("Other.exe", exe, 0))));
        var paf = wizard with { Id = "portableapps", Format = PackageFormat.PortableApps };
        onSetup = info =>
        {
            Check(info.Arguments.StartsWith("/DESTINATION=\"") && info.Arguments.EndsWith("\\\""),
                "PortableApps requires a quoted parent path with a trailing backslash.");
            var destination = info.Arguments["/DESTINATION=".Length..].Trim('"');
            var folder = Directory.CreateDirectory(Path.Combine(destination, "DemoPortable")).FullName;
            File.WriteAllBytes(Path.Combine(folder, "Demo.exe"), exe);
            Directory.CreateDirectory(Path.Combine(folder, "Data"));
            return 0;
        };
        var portable = (await Download(paf, Direct(exe)))!;
        string data = Path.Combine(Path.GetDirectoryName(portable.Path!)!, "Data", "profile");
        File.WriteAllText(data, "custom settings");
        var updated = (await Download(paf, Direct(exe) with { Version = "2" }))!;
        Check(File.ReadAllText(Path.Combine(Path.GetDirectoryName(updated.Path!)!, "Data", "profile")) == "custom settings",
            "PortableApps data was lost.");
        onSetup = info =>
        {
            var destination = info.Arguments["/DESTINATION=".Length..].Trim('"');
            var nested = Directory.CreateDirectory(Path.Combine(destination, "DemoPortable", "App", "Demo")).FullName;
            File.WriteAllBytes(Path.Combine(nested, "Demo.exe"), exe);
            return 0;
        };
        await Reject<InvalidDataException>(() => Download(paf, Direct(exe) with { Version = "3" }));
        Check(installer.Find(paf) == updated, "Replaced the portable launcher with a nested program.");
        Console.WriteLine("Passed mocked EXE, MSI, installer ZIP, PortableApps, cancellation and exit status tests.");
    }

    public async Task CheckPackages(string? directory)
    {
        int count = 0;
        // A live run uses the production HTTP client but still cannot start any application.
        var target = directory is null ? new Installer(root, PackageFile.Client, info => Task.FromResult(onSetup(info))) : installer;
        foreach (var tool in CatalogTrust.LoadFolder("catalog").Tools)
        foreach (var release in tool.Releases)
        {
            if (directory != null)
            {
                var name = SafeFiles.Name(Uri.UnescapeDataString(new Uri(release.Url!).Segments[^1]));
                string path = Path.Combine(directory, name);
                if (!File.Exists(path)) continue;
                server.Reply = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(path)) };
            }
            Task<LocalInstall?> Stage() => target.InstallAsync(tool, release, null, log, default);
            if (tool.Format is PackageFormat.PortableApps or PackageFormat.Installer or PackageFormat.InstallerZip)
            {
                string? verified = null;
                onSetup = info => { verified = Path.GetFileName(info.FileName); return 1602; };
                await Reject<OperationCanceledException>(Stage);
                Check(verified != null, $"Missing setup for {tool.Name}.");
                Console.WriteLine($"{tool.Name} {release.Version} verified {verified} (setup intercepted).");
            }
            else
            {
                var result = await Stage();
                Check(result?.Path != null && target.Find(tool) == result, $"Portable discovery failed for {tool.Name}.");
                Console.WriteLine($"{tool.Name} {release.Version} verified {Path.GetFileName(result!.Path)} (never launched).");
            }
            count++;
        }
        Check(count > 0, "No matching catalog files in the cache.");
        Console.WriteLine($"Passed {count} package checks.");
    }

    public async Task Locks()
    {
        Tool tool = app with { Id = "cancel" };
        using var cts = new CancellationTokenSource();
        var pending = new TaskCompletionSource<string>();
        var first = installer.InstallAsync(tool, new("1", SourceKind.WinGet), _ => pending.Task, log, cts.Token);
        await Reject<IOException>(() => WinGet(tool, exe));
        cts.Cancel();
        pending.SetResult("never-opened");
        await Reject<OperationCanceledException>(() => first);
        Check(installer.Find(tool) is null, "Cancelled setup left a receipt.");
        Console.WriteLine("Passed cancellation and overlapping installation tests.");
    }

    private static HttpResponseMessage Body(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Redirect)
    {
        Headers = { Location = new Uri(url, UriKind.RelativeOrAbsolute) }
    };
}

sealed class StubServer : HttpMessageHandler
{
    public Func<Uri, HttpResponseMessage> Reply { get; set; } = _ => throw new Exception("Unexpected request.");
    public List<Uri> Calls { get; } = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls.Add(request.RequestUri!);
        return Task.FromResult(Reply(request.RequestUri!));
    }
}

sealed class ProgressLog : IProgress<JobProgress>
{
    public List<JobProgress> Events { get; } = [];
    public void Report(JobProgress value) => Events.Add(value);
}
