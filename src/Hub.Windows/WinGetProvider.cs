using System.Runtime.InteropServices;
using Hub.Core;
using Microsoft.Management.Deployment;

namespace Hub.Windows;

/// <summary>Use the current user's App Installer service and only its predefined community source.</summary>
public sealed class WinGetProvider(Func<string, Task<bool>>? sourceConsent = null)
{
    private sealed record Connection(PackageManager Manager, PackageCatalog Catalog);
    private sealed record Candidate(PackageVersionId Key, PackageVersionInfo Info, PackageInstallerInfo Installer);
    private readonly object _gate = new();
    private Task<Connection>? _connection;
    private string? _acceptedSource;

    // A composite catalog snapshots installed versions. Discard it after installation or on refresh.
    public void Refresh()
    {
        lock (_gate) _connection = null;
    }

    private Task<Connection> ConnectAsync(Func<string, Task<bool>>? consent, CancellationToken token)
    {
        // Share one connection attempt across the whole scan, including when App Installer is absent.
        // Cancel only the caller's wait, since other lookups may still need the same catalog.
        lock (_gate)
            return (_connection ??= Task.Run(() => OpenAsync(consent ?? sourceConsent))).WaitAsync(token);
    }

    private async Task<Connection> OpenAsync(Func<string, Task<bool>>? consent)
    {
        var manager = new PackageManager();
        var source = manager.GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog)
            ?? throw new InvalidOperationException("The WinGet community source is unavailable.");
        var terms = source.SourceAgreements;
        if (terms.Count > 0)
        {
            var agreements = new List<string>();
            for (int i = 0; i < terms.Count; ++i)
                agreements.Add(Agreement(terms[i].Label, terms[i].Text, terms[i].Url));
            string message = "WinGet source agreements\n\n" + string.Join("\n\n", agreements);
            if (message != _acceptedSource)
            {
                if (consent == null || !await consent(message)) throw new InvalidOperationException("WinGet source agreements declined.");
                _acceptedSource = message;
            }
            source.AcceptSourceAgreements = true;
        }

        var options = new CreateCompositePackageCatalogOptions
        {
            CompositeSearchBehavior = CompositeSearchBehavior.RemotePackagesFromAllCatalogs
        };
        options.Catalogs.Add(source);
        var connection = await manager.CreateCompositePackageCatalog(options).ConnectAsync();
        if (connection.Status != ConnectResultStatus.Ok)
            throw new InvalidOperationException($"Could not open WinGet ({connection.Status}). Refresh and try again.");
        return new(manager, connection.PackageCatalog);
    }

    private static async Task<CatalogPackage?> QueryAsync(Connection connection, string id, CancellationToken token)
    {
        var query = new FindPackagesOptions();
        query.Filters.Add(new PackageMatchFilter
        {
            Field = PackageMatchField.Id, Option = PackageFieldMatchOption.Equals, Value = id
        });
        var result = await connection.Catalog.FindPackagesAsync(query).AsTask(token);
        if (result.Status != FindPackagesResultStatus.Ok || result.Matches.Count != 1) return null;
        var package = result.Matches[0].CatalogPackage;
        return package.Id == id ? package : null;
    }

    // Catalog lookups can synchronously contact the service even from a WinRT property getter.
    // Keep them on thread-pool MTA threads and allow other sources to work if WinGet fails.
    private Task<T?> ReadAsync<T>(Tool tool, Func<CatalogPackage, T?> read, CancellationToken token) where T : class =>
        Task.Run(async () =>
        {
            if (string.IsNullOrEmpty(tool.WinGetId)) return null;
            try
            {
                var connection = await ConnectAsync(null, token);
                var package = await QueryAsync(connection, tool.WinGetId, token);
                return package == null ? null : read(package);
            }
            catch (Exception ex) when (Unavailable(ex))
            {
                System.Diagnostics.Trace.WriteLine($"WinGet {tool.WinGetId}: {ex.Message}");
                return null;
            }
        }, token).WaitAsync(token);

    private static bool Unavailable(Exception ex) => ex is COMException or InvalidOperationException
        or UnauthorizedAccessException or IOException or NotSupportedException or InvalidCastException
        or TypeInitializationException or TypeLoadException or DllNotFoundException or ArgumentException;

    public sealed record PackageState(LocalInstall? Installed, Release? Available);

    // Both properties come from the same package and WinGet catalog snapshot.
    public Task<PackageState?> InspectAsync(Tool tool, CancellationToken token) =>
        ReadAsync<PackageState>(tool, package =>
        {
            var installed = Installed(tool, package);
            var selected = tool.UseWinGet ? Select(tool, package, tool.StableVersion) : null;
            return new(installed, selected == null ? null : new(selected.Key.Version, SourceKind.WinGet));
        }, token);

    public Task<LocalInstall?> FindInstalledAsync(Tool tool, CancellationToken token) =>
        ReadAsync(tool, package => Installed(tool, package), token);

    private static LocalInstall? Installed(Tool tool, CatalogPackage package)
    {
        var installed = package.InstalledVersion;
        if (installed == null) return null;
        string path = installed.GetMetadata(PackageVersionMetadataField.InstalledLocation);
        if (WindowsDetector.PaidEdition(tool, installed.DisplayName) || WindowsDetector.PaidEdition(tool, path))
            return null;
        var version = VersionOrder.Compare(installed.Version, "0") is > 0 ? installed.Version : null;
        return WindowsDetector.FromLocation(tool, path, version) ?? new LocalInstall(null, version);
    }

    private static Candidate? Select(Tool tool, CatalogPackage package, string? exact)
    {
        // AvailableVersions has no ordering guarantee. Avoid preview channels and mixed stable/beta IDs.
        string? target = exact ?? package.DefaultInstallVersion?.Version;
        if (VersionOrder.Compare(target, "0") is not > 0) return null;
        var versions = package.AvailableVersions;
        for (int i = 0; i < versions.Count; ++i)
        {
            var key = versions[i];
            if (key.Version != target || (!string.IsNullOrEmpty(key.Channel) &&
                !key.Channel.Equals("stable", StringComparison.OrdinalIgnoreCase))) continue;
            var info = package.GetPackageVersionInfo(key);
            // Some IDs publish both an install wizard and a portable archive. Resolve
            // the format we can stage and require it again when the download starts.
            var options = new InstallOptions
            {
                InstallerType = tool.Format switch
                {
                    PackageFormat.PortableZip or PackageFormat.InstallerZip => PackageInstallerType.Zip,
                    PackageFormat.PortableExe => PackageInstallerType.Portable,
                    _ => PackageInstallerType.Unknown
                }
            };
            if (info == null || !info.HasApplicableInstaller(options)) continue;
            var installer = info.GetApplicableInstaller(options);
            if (installer == null) continue;
            if (tool.Format == PackageFormat.PortableExe && installer.InstallerType != PackageInstallerType.Portable)
                continue;
            if (tool.Format is PackageFormat.PortableZip or PackageFormat.InstallerZip &&
                installer.InstallerType != PackageInstallerType.Zip) continue;
            return new(key, info, installer);
        }
        return null;
    }

    private static string Agreement(string label, string text, string url) =>
        string.Join("\n", new[] { label, text, url }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private static async Task<bool> AcceptAsync(Tool tool, Candidate selected, Func<string, Task<bool>> consent)
    {
        var terms = selected.Info.GetCatalogPackageMetadata().Agreements;
        if (terms.Count == 0) return false;
        var agreements = new List<string>();
        for (int i = 0; i < terms.Count; ++i)
            agreements.Add(Agreement(terms[i].Label, terms[i].Text, terms[i].Url));
        if (!await consent($"{tool.Name} {selected.Key.Version}\n\n" + string.Join("\n\n", agreements)))
            throw new OperationCanceledException("Package agreements declined.");
        return true;
    }

    private async Task<(PackageManager Manager, CatalogPackage Package, Candidate Selected)> PrepareAsync(
        Tool tool, Release release, Func<string, Task<bool>> consent, CancellationToken token)
    {
        if (!tool.UseWinGet || string.IsNullOrEmpty(tool.WinGetId) || release.Source != SourceKind.WinGet ||
            (tool.StableVersion != null && tool.StableVersion != release.Version))
            throw new InvalidOperationException($"WinGet is not configured for this release of {tool.Name}.");
        try
        {
            var connection = await ConnectAsync(consent, token);
            var package = await QueryAsync(connection, tool.WinGetId, token);
            if (package == null || Select(tool, package, release.Version) is not { } selected)
                throw new InvalidDataException($"No compatible WinGet package for {tool.Name} {release.Version}. Refresh and try again.");
            return (connection.Manager, package, selected);
        }
        catch (Exception ex) when (Unavailable(ex) && ex is not InvalidOperationException)
        {
            throw new InvalidOperationException("WinGet is unavailable. Check your connection and update Microsoft App Installer.", ex);
        }
    }

    public Task<string> DownloadAsync(Tool tool, Release release, string directory, IProgress<JobProgress> progress,
        Func<string, Task<bool>> consent, CancellationToken token) => Task.Run(async () =>
    {
        var (manager, package, selected) = await PrepareAsync(tool, release, consent, token);
        string folder = Path.GetFullPath(directory);
        Directory.CreateDirectory(folder);
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) || Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidDataException("WinGet requires an empty staging directory.");
        var options = new DownloadOptions
        {
            DownloadDirectory = folder,
            PackageVersionId = selected.Key,
            Architecture = selected.Installer.Architecture,
            InstallerType = selected.Installer.InstallerType,
            SkipDependencies = true,
            AllowHashMismatch = false,
            AcceptPackageAgreements = await AcceptAsync(tool, selected, consent)
        };
        token.ThrowIfCancellationRequested();
        var reporter = new InlineProgress<PackageDownloadProgress>(p =>
            progress.Report(Downloading(p.BytesDownloaded, p.BytesRequired)));
        var result = await manager.DownloadPackageAsync(package, options).AsTask(token, reporter);
        token.ThrowIfCancellationRequested();
        if (result.Status != DownloadResultStatus.Ok)
            throw Failure("download", result.Status, result.ExtendedErrorCode);

        // The manifest YAML sits next to the artifact. Only return the expected verified payload.
        string extension = tool.Format is PackageFormat.PortableZip or PackageFormat.InstallerZip ? ".zip" : ".exe";
        var files = Directory.GetFiles(folder, "*" + extension);
        if (files.Length != 1 || File.GetAttributes(files[0]).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("WinGet did not return one matching package file.");
        return files[0];
    }, token);

    public Task InstallAsync(Tool tool, Release release, bool upgrade, IProgress<JobProgress> progress,
        Func<string, Task<bool>> consent, CancellationToken token) => Task.Run(async () =>
    {
        var (manager, package, selected) = await PrepareAsync(tool, release, consent, token);
        if (upgrade && (package.InstalledVersion == null || !package.IsUpdateAvailable ||
            VersionOrder.Compare(release.Version, package.InstalledVersion.Version) is not > 0))
            throw new InvalidOperationException("WinGet cannot verify an applicable update for this installation.");
        if (!upgrade && package.InstalledVersion != null)
            throw new InvalidOperationException("WinGet already detects this application. Refresh to check for updates.");
        var options = new InstallOptions
        {
            PackageVersionId = selected.Key,
            PackageInstallMode = PackageInstallMode.Default,
            AllowHashMismatch = false,
            AcceptPackageAgreements = await AcceptAsync(tool, selected, consent)
        };
        token.ThrowIfCancellationRequested();
        var operation = upgrade ? manager.UpgradePackageAsync(package, options) : manager.InstallPackageAsync(package, options);
        int started = 0;
        var reporter = new InlineProgress<InstallProgress>(p =>
        {
            if (p.State == PackageInstallProgressState.Queued) progress.Report(new("Queued"));
            else if (p.State == PackageInstallProgressState.Downloading)
                progress.Report(Downloading(p.BytesDownloaded, p.BytesRequired));
            else
            {
                Interlocked.Exchange(ref started, 1);
                progress.Report(new(p.State == PackageInstallProgressState.Installing ? "Installing" : "Finishing", CanCancel: false));
            }
        });
        // WinGet cannot interrupt a running vendor installer. Wait for its actual result.
        using var cancel = token.Register(() =>
        {
            if (Volatile.Read(ref started) != 0) return;
            try { operation.Cancel(); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        });
        try
        {
            var result = await operation.AsTask(reporter);
            if (result.Status != InstallResultStatus.Ok)
            {
                if (Volatile.Read(ref started) == 0) token.ThrowIfCancellationRequested();
                throw Failure(upgrade ? "update" : "install", result.Status, result.ExtendedErrorCode);
            }
            progress.Report(new(result.RebootRequired ? "Installed · restart required" : "Installed", 100, false));
        }
        finally { Refresh(); }
    }, token);

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static JobProgress Downloading(ulong bytes, ulong total) =>
        new("Downloading", total == 0 ? null : Math.Min(100, 100d * bytes / total));

    private static InvalidOperationException Failure(string action, object status, Exception? error) =>
        new($"WinGet {action} failed ({status}{(error == null ? "" : $", 0x{error.HResult:X8}")}).", error);
}
