using System.ComponentModel;
using System.Diagnostics;
using Hub.Core;

namespace Hub.Install;

public sealed class Installer
{
    private readonly string root;
    private readonly HttpClient client;
    private readonly Func<ProcessStartInfo, Task<int>> start;

    public Installer(string root) : this(root, PackageFile.Client, StartAsync) { }

    internal Installer(string root, HttpClient client, Func<ProcessStartInfo, Task<int>> start)
    {
        this.root = Path.GetFullPath(root);
        this.client = client;
        this.start = start;
    }

    public LocalInstall? Find(Tool tool)
    {
        if (!tool.Portable || !Directory.Exists(root)) return null;
        SafeFiles.CheckEntry(root);
        return new PortableStore(Path.Combine(root, SafeFiles.Name(tool.Id)), tool).Find();
    }

    public async Task<LocalInstall?> InstallAsync(Tool tool, Release release, Func<string, Task<string>>? winGetDownload,
        IProgress<JobProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (tool.Format == PackageFormat.Manual || VersionOrder.Compare(release.Version, "0") is not > 0)
            throw new InvalidOperationException("No supported stable package was selected.");
        if (tool.Executables.Length == 0) throw new InvalidDataException("A launch target is required.");
        var home = Path.Combine(root, SafeFiles.Name(tool.Id));
        Directory.CreateDirectory(root);
        SafeFiles.CheckEntry(root);
        Directory.CreateDirectory(home);
        SafeFiles.CheckEntry(home);
        using var exclusive = File.Open(Path.Combine(home, ".install.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var store = new PortableStore(home, tool);
        if (tool.Portable && VersionOrder.Compare(release.Version, store.Find()?.Version) is < 0)
            throw new InvalidOperationException("The installed program is newer than the requested release.");

        var staging = Path.Combine(home, ".work-" + Guid.NewGuid().ToString("N"));
        var downloads = Path.Combine(staging, "download");
        var payload = Path.Combine(staging, "payload");
        try
        {
            Directory.CreateDirectory(downloads);
            Directory.CreateDirectory(payload);
            await using var package = await PackageFile.OpenAsync(client, tool, release, downloads, winGetDownload,
                progress, token).ConfigureAwait(false);
            if (tool.Format is PackageFormat.PortableZip or PackageFormat.InstallerZip)
            {
                progress.Report(new("Extracting"));
                await SafeFiles.ExtractAsync(package, payload, token).ConfigureAwait(false);
            }

            if (tool.Format is PackageFormat.Installer or PackageFormat.InstallerZip or PackageFormat.PortableApps)
            {
                var setup = tool.Format == PackageFormat.InstallerZip
                    ? SafeFiles.Find(payload, tool.InstallerFile ?? throw new InvalidDataException("Missing installer filename."))
                    : package.Name;
                await RunSetupAsync(setup, tool, payload, progress, token).ConfigureAwait(false);
                if (!tool.Portable) return null;
            }
            else if (tool.Format == PackageFormat.PortableExe)
            {
                var path = Path.Combine(payload, SafeFiles.Name(tool.Executables[0]));
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await package.CopyToAsync(output, token).ConfigureAwait(false);
            }

            if (!tool.Portable) throw new InvalidDataException("Unsupported package format.");
            token.ThrowIfCancellationRequested();
            progress.Report(new("Checking application"));
            string executable = SafeFiles.Find(payload, tool.Executables);
            if (tool.Format == PackageFormat.PortableApps &&
                Path.GetRelativePath(payload, executable).Count(c => c == Path.DirectorySeparatorChar) > 1)
                throw new InvalidDataException("PortableApps launcher missing. Keep the suggested setup destination.");
            SafeFiles.CheckExecutable(executable);
            if (tool.Format != PackageFormat.PortableApps)
                Authenticode.Check(executable, tool.Publisher);
            return store.Publish(payload, executable, release.Version, token);
        }
        finally
        {
            SafeFiles.TryRemove(staging);
        }
    }

    private async Task RunSetupAsync(string path, Tool tool, string payload, IProgress<JobProgress> progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var guard = File.OpenRead(path);
        bool msi = path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
        if (msi)
        {
            // MSI databases are Windows compound files. Reject mismatched formats before invoking msiexec.
            byte[] marker = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
            byte[] header = new byte[marker.Length];
            guard.ReadExactly(header);
            if (tool.Format == PackageFormat.PortableApps || !header.AsSpan().SequenceEqual(marker))
                throw new InvalidDataException("Expected a Windows Installer database.");
        }
        else SafeFiles.CheckExecutable(path);
        Authenticode.Check(path, tool.Publisher);
        var info = new ProcessStartInfo
        {
            FileName = msi ? Path.Combine(Environment.SystemDirectory, "msiexec.exe") : path,
            WorkingDirectory = Path.GetDirectoryName(path)!,
            UseShellExecute = true
        };
        if (msi)
        {
            info.ArgumentList.Add("/i");
            info.ArgumentList.Add(path);
            info.ArgumentList.Add("/norestart");
        }
        else if (tool.Format == PackageFormat.PortableApps)
        {
            // PortableApps expects a quoted parent directory ending in a backslash (portableapps.com/node/52241).
            info.Arguments = $"/DESTINATION=\"{payload}\\\"";
        }
        token.ThrowIfCancellationRequested();
        progress.Report(new(tool.Format == PackageFormat.PortableApps
            ? "Complete setup using the suggested destination" : "Complete the installer", CanCancel: false));
        // Once started, let the installer finish even if the caller closes its window.
        var exit = await start(info).ConfigureAwait(false);
        if (exit is 1602 or 1223) throw new OperationCanceledException("Setup was cancelled.");
        if (exit is not (0 or 3010 or 1641))
            throw new InvalidOperationException($"Setup exited with code {exit}.");
        if (exit is 3010 or 1641)
            progress.Report(new("Installed · restart required", 100, false));
    }

    private static async Task<int> StartAsync(ProcessStartInfo info)
    {
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start setup.");
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Setup was cancelled.", ex);
        }
    }
}
