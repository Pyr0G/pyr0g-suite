using System.IO.Compression;
using System.Reflection.PortableExecutable;

namespace Hub.Install;

internal static class SafeFiles
{
    // Validate Windows path segments even when the catalog or archive was built on Unix.
    public static string Name(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.EndsWith(' ') ||
            name.EndsWith('.') || name.Any(c => c < 32 || "<>:\"/\\|?*".Contains(c)))
            throw new InvalidDataException("Unsafe file or directory name.");

        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "NUL" or "PRN" or "AUX" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(stem[3])))
            throw new InvalidDataException("Reserved Windows device name.");
        return name;
    }

    public static string Child(string root, string relative)
    {
        foreach (var part in relative.Split(['/', '\\']))
            root = Path.Combine(root, Name(part));
        return root;
    }

    public static void CheckEntry(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Links and junctions are not allowed in managed packages.");
    }

    public static string CheckFile(string root, string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Expected an absolute package path.");
        CheckEntry(root);
        foreach (var part in Path.GetRelativePath(root, path).Split(['/', '\\']))
        {
            root = Path.Combine(root, Name(part));
            CheckEntry(root);
        }
        if (!File.Exists(root))
            throw new InvalidDataException("Expected a file inside the managed directory.");
        return root;
    }

    public static IEnumerable<string> Files(string directory, int depth = 0)
    {
        if (depth > 64) throw new InvalidDataException("Too many nested program folders.");
        CheckEntry(directory);
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            CheckEntry(path);
            if (Directory.Exists(path))
            {
                foreach (var file in Files(path, depth + 1))
                    yield return file;
            }
            else yield return path;
        }
    }

    // Choose the publisher's launcher over architecture-specific copies in subdirectories.
    public static string Find(string directory, params string[] names)
    {
        var files = Files(directory).ToArray();
        foreach (var name in names)
        {
            Name(name);
            var matches = files.Where(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase))
                .GroupBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).OrderBy(g => g.Key).FirstOrDefault();
            if (matches is null) continue;
            if (matches.Count() != 1)
                throw new InvalidDataException($"Ambiguous package. More than one {name} was found.");
            return matches.Single();
        }
        throw new InvalidDataException($"Package is missing the expected program ({string.Join(", ", names)}).");
    }

    public static void CheckExecutable(string path)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a Windows executable.");
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var header = pe.PEHeaders.CoffHeader;
        if (pe.PEHeaders.PEHeader is null || header.Machine is not (Machine.Amd64 or Machine.I386) ||
            !header.Characteristics.HasFlag(Characteristics.ExecutableImage) ||
            header.Characteristics.HasFlag(Characteristics.Dll))
            throw new InvalidDataException("Expected an x64 or x86 Windows application.");
    }

    public static async Task ExtractAsync(Stream input, string directory, CancellationToken token)
    {
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > 16_384)
            throw new InvalidDataException("Archive contains too many files.");
        long remaining = 4L * 1024 * 1024 * 1024;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            bool folder = name.EndsWith('/');
            if (entry.Length < 0 || entry.Length > remaining || name.Length > 1024 || name.Count(c => c == '/') > 48 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                throw new InvalidDataException("Unsafe archive entry or extraction limit exceeded.");
            remaining -= entry.Length;
            var path = Child(directory, folder ? name[..^1] : name);
            Directory.CreateDirectory(folder ? path : Path.GetDirectoryName(path)!);
            if (folder) continue;
            using var source = entry.Open();
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await source.CopyToAsync(output, token).ConfigureAwait(false);
            if (output.Length != entry.Length)
                throw new InvalidDataException("Incomplete archive entry.");
        }
    }

    public static void TryRemove(string directory)
    {
        // Only called on private, generated staging or generation paths. Never follow a junction.
        try
        {
            if (!Directory.Exists(directory)) return;
            CheckEntry(directory);
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A vendor installer or the running app may still hold a file open.
        }
    }
}
