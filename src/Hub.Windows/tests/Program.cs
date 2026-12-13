using Hub.Core;
using Hub.Windows;

// No installation, execution of utilities, or changes to the registry in either mode.
static void Check(bool success, string message)
{
    if (!success) throw new Exception(message);
}

var catalog = CatalogTrust.LoadFolder(Path.Combine(AppContext.BaseDirectory, "catalog"));
Tool ToolById(string id) => catalog.Tools.Single(t => t.Id == id);
var free = ToolById("revo-uninstaller");
Check(WindowsDetector.Matches(free, "REVO Uninstaller 2.7.5 (64-bit)"), "Versioned registry name");
Check(!WindowsDetector.Matches(free, "Revo Uninstaller Pro 5.2"), "Pro must not match Free");
Check(!WindowsDetector.Matches(free, "Revo Uninstaller Extension"), "No partial registry matches");
Check(WindowsDetector.PaidEdition(free, @"C:\Tools\RevoUninstallerPro_Portable\RevoUnin.exe"), "Pro path");
Check(WindowsDetector.PaidEdition(ToolById("revo-registry-cleaner"), "Revo Registry Cleaner Pro"), "Pro cleaner");
Check(WindowsDetector.PaidEdition(ToolById("oosu10"), "oosu_Premium_ENU3.exe"), "Premium O&O");
Check(!WindowsDetector.PaidEdition(free, @"C:\Program Files\Revo Uninstaller\RevoUnin.exe"), "Free path");

string self = Environment.ProcessPath!;
var demo = free with { RegistryNames = [], Paths = [self], Executables = [Path.GetFileName(self)], WinGetId = null };
Check(new WindowsDetector().Find(demo)?.Path == self, "Offline executable validation");
Check(WindowsDetector.Inspect(demo, self + " --bad") == null, "Reject command lines");
Check(WindowsDetector.Inspect(demo, Path.GetFileName(self)) == null, "Reject relative paths");
Check(WindowsDetector.Inspect(free, self) == null, "Reject unexpected executable names");
Check(WindowsDetector.Inspect(demo, self, "Unknown")?.Version != "Unknown", "Reject unknown version");

var provider = new WinGetProvider();
Check(await provider.InspectAsync(demo, default) == null, "No package ID");
Check(ReleasePolicy.Select(free, new("999", SourceKind.WinGet))?.Source != SourceKind.WinGet, "Detection only");
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    try
    {
        await provider.FindInstalledAsync(free, cancelled.Token);
        throw new Exception("Cancellation was ignored");
    }
    catch (OperationCanceledException) { }
}
Console.WriteLine("Passed Windows detection, edition, path and cancellation checks.");

if (args is not ["--online"]) return;
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var tools = catalog.Tools.Where(t => t.WinGetId != null && t.UseWinGet).ToArray();
await Parallel.ForEachAsync(tools, new ParallelOptions { CancellationToken = timeout.Token, MaxDegreeOfParallelism = 4 },
    async (tool, token) =>
    {
        var release = (await provider.InspectAsync(tool, token))?.Available;
        Check(release?.Source == SourceKind.WinGet, "Unresolved WinGet package " + tool.WinGetId);
        Check(tool.StableVersion == null || tool.StableVersion == release!.Version, "Version pin for " + tool.WinGetId);
        Console.WriteLine($"{tool.WinGetId} {release!.Version}");
    });
provider.Refresh();
Check((await provider.InspectAsync(tools.First(), timeout.Token))?.Available != null, "Reconnect after refresh");
Console.WriteLine($"Passed {tools.Length} live WinGet queries and refresh.");
