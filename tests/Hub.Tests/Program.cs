using Hub.Desktop;
using Hub.Core;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class Program
{
    private static void Assert(bool valid, string message)
    {
        if (!valid) throw new Exception(message);
    }

    private static void Reject<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var root = Directory.CreateTempSubdirectory("Hub-tests-");
        try
        {
            var storage = new Storage(root.FullName);
            var catalog = storage.ReadCatalog();
            CheckCatalog(catalog);
            // Do not invoke App.OnStartup, which creates a second window using the real user profile.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.Source = new Uri("pack://application:,,,/Hub.Desktop;component/Theme.xaml");
            int result = 1;
            app.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await CheckUI(storage, catalog, args);
                    Console.WriteLine("Passed library, onboarding, search, filters, skip, update and WPF rendering checks.");
                    result = 0;
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally { app.Shutdown(); }
            });
            app.Run();
            return result;
        }
        finally { root.Delete(true); }
    }

    private static void CheckCatalog(Catalog catalog)
    {
        Assert(catalog.Tools.Length >= 31 && catalog.Tools.Select(t => t.Category).Distinct().Count() >= 11, "Incomplete catalog");
        Assert(catalog.Tools.Where(t => t.Id is "revo-uninstaller" or "revo-registry-cleaner" or "oosu10")
            .All(t => t.Portable && t.Name.Contains("Free")), "Free editions");
        var pinned = catalog.Tools.Single(t => t.Id == "testdisk");
        Assert(ReleasePolicy.Select(pinned, new("999", SourceKind.WinGet))?.Version == pinned.StableVersion, "Stable pin");
        var sample = catalog.Tools.Single(t => t.Id == "fancontrol");
        var current = sample.Releases.Single();
        Assert(ReleasePolicy.Select(sample, new(current.Version, SourceKind.WinGet))?.Source == SourceKind.WinGet, "Tie");
        Assert(ReleasePolicy.Select(sample, new("1", SourceKind.WinGet)) == current, "Newer upstream");
        Assert(VersionOrder.Compare("4.10", "4.9") == 1 && VersionOrder.Compare("v2.00", "2") == 0 &&
            VersionOrder.Compare("3.4-beta", "2") == null && VersionOrder.Compare("2026-03-19", "2025-11-01") == 1, "Version order");
        Assert(!ReleasePolicy.ShowUpdate("unknown", current, null) && !ReleasePolicy.ShowUpdate(current.Version, current, null), "No downgrade");
        Assert(!ReleasePolicy.ShowUpdate("1", current, current.Version) && ReleasePolicy.ShowUpdate("1", current, "2"), "Skip one version");
        Reject<InvalidDataException>(() => CatalogTrust.Validate(new(1, [sample, sample])));
        Reject<InvalidDataException>(() => CatalogTrust.Validate(new(1, [sample with { Executables = [@"..\bad.exe"] }])));
        Reject<InvalidDataException>(() => CatalogTrust.Validate(new(1, [sample with { Releases = [current with { Url = "https://other.invalid/file" }] }])));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signed = CatalogTrust.Sign(catalog, key.ExportPkcs8PrivateKeyPem());
        var pub = key.ExportSubjectPublicKeyInfoPem();
        Assert(CatalogTrust.Verify(signed, pub).Tools.Length == catalog.Tools.Length, "Signature");
        Reject<CryptographicException>(() => CatalogTrust.Verify(signed, Brand.PublicKey));
        var json = JsonNode.Parse(signed)!;
        json["payload"] = Convert.ToBase64String([1, 2, 3]);
        Reject<CryptographicException>(() => CatalogTrust.Verify(json.ToJsonString(), pub));
        Console.WriteLine("Passed edition, release ordering, signature, invalid download and schema checks.");
    }

    private static async Task CheckUI(Storage storage, Catalog catalog, string[] args)
    {
        var model = new ShellViewModel(storage);
        var window = new MainWindow { DataContext = model, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -4000, Left = -4000 };
        window.Show();
        var metadata = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(Brand).Assembly.Location);
        Assert(window.Title == Brand.Name && metadata.FileDescription == Brand.Name, "Window and Windows file branding");
        if (args.Contains("--online")) await model.LoadAsync();
        else
        {
            await model.DetectAsync(catalog);
            foreach (var item in model.Visible) { item.Checking = false; item.Update(); }
        }
        Assert(model.Quick && !model.CanInstall && model.Visible.Length == catalog.Tools.Length, "Initial view");
        Assert(!Directory.Exists(storage.Portables), "An app was installed at startup");
        if (args.Contains("--online"))
        {
            int resolved = model.Visible.Count(i => i.Available != null);
            Console.WriteLine($"{resolved} release candidates available. {model.Status}");
            Assert(resolved >= 29, "Unresolved release candidates");
        }
        await Render("setup");
        var group = model.Groups.First(g => g.Selectable);
        model.SelectGroup.Execute(group);
        Assert(model.CanInstall && group.Items.Where(i => i.CanSelect).All(i => i.Selected), "Category selection");
        model.Home.Execute(null);
        Assert(!model.Quick && !model.CanInstall && !Directory.Exists(storage.Portables), "Skip");
        await Render("library");
        model.SwitchView.Execute("Grid");
        await Render("grid");
        model.Query = "Wireshark";
        Assert(model.Visible.Single().Definition.Id == "wireshark", "Search");
        model.Query = "";
        model.CurrentSection = model.Sections.Single(s => s.Name == "GPU");
        Assert(model.Visible.Length >= 4 && model.Visible.All(i => i.Category == "GPU"), "Category");
        model.Sort.Execute(null);
        Assert(model.Visible.First().Name == model.Visible.MaxBy(i => i.Name, StringComparer.OrdinalIgnoreCase)!.Name, "Sort");
        model.Home.Execute(null);
        var test = model.Visible.Single(i => i.Definition.Id == "fancontrol");
        test.Local = new LocalInstall("fixture.exe", "1.0");
        test.Error = "Canceled update";
        Assert(test.Primary == "Launch", "Failed update must leave launch available");
        Assert(ShellViewModel.MergeInstall(new(null), test.Local) == test.Local, "WinGet recovered launch path");
        Assert(ShellViewModel.MergeInstall(new("a.exe", "1.55"), new(null, "1.55.0.133"))?.Version == "1.55.0.133",
            "WinGet expanded a truncated registry version");
        Assert(ShellViewModel.MergeInstall(test.Local with { Managed = true }, new("other.exe", "2"))?.Managed == true,
            "Keep managed install");
        model.StateFilter = "Updates";
        Assert(model.Visible.Contains(test), "Update badge");
        test.Error = null;
        model.SwitchView.Execute("List");
        window.Width = 1000;
        await Render("updates");
        model.SwitchView.Execute("Grid");
        model.SkipVersion.Execute(test);
        Assert(!model.Visible.Contains(test) && storage.Read().Skipped.ContainsKey("fancontrol"), "Skip update");
        model.Restore.Execute(null);
        Assert(model.Visible.Contains(test), "Restore");
        model.StateFilter = "Installed";
        Assert(model.Visible.All(i => i.Installed), "Installed filter");
        model.StateFilter = "Not installed";
        Assert(model.Visible.All(i => !i.Installed), "Missing filter");
        var reopened = new ShellViewModel(storage);
        Assert(!reopened.Quick && reopened.Grid, "View persistence");
        reopened.Setup.Execute(null);
        Assert(reopened.Quick, "Reopen setup");
        var folder = Directory.CreateDirectory(Path.Combine(storage.Portables, "fixture"));
        foreach (var name in new[] { "Example.exe", "Example64.exe", "Example64a.exe", "Second.exe" })
            File.WriteAllText(Path.Combine(folder.FullName, name), "");
        var tools = ToolPicker.Discover(catalog.Tools.Single(t => t.Launch == LaunchKind.Sysinternals), folder.FullName);
        Assert(tools.Length == 2 && tools.First().Name == "Example64.exe", "Architecture deduplication");
        window.Close();

        async Task Render(string name)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var frame = (FrameworkElement)window.Content;
            frame.UpdateLayout();
            Assert(frame.ActualWidth >= 900 && frame.ActualHeight > 500, "Incorrect render size");
            if (!args.Contains("--screenshots")) return;
            Directory.CreateDirectory("artifacts");
            var bitmap = new RenderTargetBitmap((int)frame.ActualWidth, (int)frame.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(frame);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create($"artifacts/{name}.png");
            encoder.Save(output);
        }
    }
}
