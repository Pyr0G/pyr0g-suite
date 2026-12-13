using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Hub.Core;

namespace Hub.Install;

// Each generation is complete before the one small receipt pointing to it is replaced.
internal sealed class PortableStore(string home, Tool tool)
{
    private const int MaxReceiptBytes = 4 * 1024 * 1024;
    private sealed record Receipt(Guid Generation, Guid? Previous, string Version, string Executable,
        Dictionary<string, string>? Defaults = null);
    private string Pointer => Path.Combine(home, "current.json");
    private string Folder(Guid generation) => Path.Combine(home, generation.ToString("N"));

    private (Receipt? Receipt, LocalInstall? Install) Read()
    {
        try
        {
            if (!File.Exists(Pointer)) return default;
            SafeFiles.CheckEntry(home);
            SafeFiles.CheckEntry(Pointer);
            if (new FileInfo(Pointer).Length > MaxReceiptBytes) return default;
            var current = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(Pointer), HubJson.Options);
            if (current is null || current.Generation == Guid.Empty || VersionOrder.Compare(current.Version, "0") is not > 0 ||
                !tool.Executables.Contains(Path.GetFileName(current.Executable), StringComparer.OrdinalIgnoreCase))
                return default;
            var directory = Folder(current.Generation);
            var path = SafeFiles.CheckFile(directory, SafeFiles.Child(directory, current.Executable));
            SafeFiles.CheckExecutable(path);
            return (current, new(path, current.Version, Managed: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or BadImageFormatException or JsonException)
        {
            // A moved, deleted, or malformed installation is repairable, never a launch target.
            return default;
        }
    }

    public LocalInstall? Find() => Read().Install;

    public LocalInstall Publish(string payload, string path, string version, CancellationToken token)
    {
        var (old, installed) = Read();
        var next = Path.GetDirectoryName(path)!;
        // Some archives ship hundreds of settings-like resources, e.g. Revo's lang/*.ini.
        // Record the publisher's versions before restoring user changes.
        var defaults = Settings(next, token).ToDictionary(f => Path.GetRelativePath(next, f), Hash);
        if (old is not null)
        {
            if (VersionOrder.Compare(version, old.Version) is < 0)
                throw new InvalidOperationException("The installed program is newer than the requested release.");
            EnsureClosed(Folder(old.Generation));
            var previous = Path.GetDirectoryName(installed!.Path!)!;
            foreach (var file in Settings(previous, token))
            {
                var relative = Path.GetRelativePath(previous, file);
                if (old.Defaults != null && old.Defaults.TryGetValue(relative, out var original) && original == Hash(file))
                    continue;
                var target = SafeFiles.Child(next, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }

        var current = new Receipt(Guid.NewGuid(), old?.Generation, version, Path.GetRelativePath(payload, path), defaults);
        var receipt = JsonSerializer.Serialize(current, HubJson.Options);
        if (System.Text.Encoding.UTF8.GetByteCount(receipt) > MaxReceiptBytes)
            throw new InvalidDataException("Too many default configuration files.");
        var destination = Folder(current.Generation);
        var launch = SafeFiles.Child(destination, current.Executable);
        token.ThrowIfCancellationRequested();
        Directory.Move(payload, destination);
        try
        {
            AtomicFile.Write(Pointer, receipt);
        }
        catch
        {
            SafeFiles.TryRemove(destination);
            throw;
        }

        // Keep one backup of the complete previous program, including any unrecognized settings.
        if (old?.Previous is Guid older && older != old.Generation && older != current.Generation)
            SafeFiles.TryRemove(Folder(older));
        return new(launch, version, Managed: true);
    }

    private void EnsureClosed(string directory)
    {
        var applicationNames = SafeFiles.Files(directory).Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                string? executable;
                try
                {
                    if (!applicationNames.Contains(process.ProcessName)) continue;
                    executable = process.MainModule?.FileName;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    continue; // system process, inaccessible, or already exited
                }
                if (executable?.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true)
                    throw new InvalidOperationException($"Close {tool.Name} before updating.");
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private IEnumerable<string> Settings(string folder, CancellationToken token)
    {
        foreach (var file in SafeFiles.Files(folder))
        {
            token.ThrowIfCancellationRequested();
            string extension = Path.GetExtension(file).ToLowerInvariant();
            if (tool.Format == PackageFormat.PortableApps)
            {
                var relative = Path.GetRelativePath(folder, file);
                if (!relative.StartsWith("Data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    extension is ".exe" or ".dll" or ".cmd" or ".bat" or ".ps1" or ".lnk") continue;
            }
            else if (extension is not (".ini" or ".cfg" or ".pcfg" or ".conf" or ".xml" or ".json" or ".toml" or ".settings") ||
                     file.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                     file.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                continue;

            yield return file;
        }
    }
}
