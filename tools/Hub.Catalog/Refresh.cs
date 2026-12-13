using System.Security.Cryptography;
using System.Text.Json;
using Hub.Core;
using Hub.Install;

namespace Hub.CatalogTool;

internal sealed class Refresh(HttpClient client)
{
    private readonly Feeds feeds = new(client);
    private const long MaxBytes = 1024L * 1024 * 1024;

    private static Tool WithRelease(Tool tool, Release updated)
    {
        if (updated.Url != Feeds.Url(tool, updated.Version)
            || updated.Source != (tool.Feed == "github" ? SourceKind.GitHub : SourceKind.Publisher)
            || updated.Size is not (> 0 and <= MaxBytes)
            || !tool.Hosts.Contains(new Uri(updated.Url).IdnHost, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unsupported release for {tool.Id}.");
        return tool with
        {
            Releases = [updated],
            InstallerFile = tool.Feed == "evga" ? $"EVGA Precision X1_{updated.Version}.exe" : tool.InstallerFile,
            StableVersion = tool.Feed == "testdisk" ? updated.Version : tool.StableVersion
        };
    }

    private static void Compare(Release baseline, Release incoming)
    {
        var order = VersionOrder.Compare(incoming.Version, baseline.Version);
        if (order is null or < 0)
            throw new InvalidDataException("A downgrade or unknown version requires review.");
        if (order == 0 && (!string.Equals(baseline.Sha256, incoming.Sha256, StringComparison.OrdinalIgnoreCase)
            || baseline.Size != incoming.Size))
            throw new InvalidDataException("The contents of an existing release changed. Review them before publishing.");
    }

    // The signing job derives all commands, executables, IDs and allowed hosts from the trusted checkout.
    internal static void Validate(Catalog definitions, Catalog candidate)
    {
        CatalogTrust.Validate(candidate);
        if (definitions.Tools.Length != candidate.Tools.Length)
            throw new InvalidDataException("The package count changed during refresh.");
        foreach (var (original, tool) in definitions.Tools.Zip(candidate.Tools))
        {
            var expected = original;
            if (original.Feed != null)
            {
                var release = tool.Releases.Single();
                Compare(original.Releases.Single(), release);
                expected = WithRelease(original, release);
            }
            if (JsonSerializer.Serialize(expected, HubJson.Options) != JsonSerializer.Serialize(tool, HubJson.Options))
                throw new InvalidDataException($"Unexpected metadata change for {original.Id}.");
        }
    }

    public async Task<Catalog> RunAsync(Catalog definitions, Catalog? previous)
    {
        Validate(definitions, definitions);
        var revision = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (previous != null && previous.Revision >= revision)
            throw new InvalidDataException("Previous revision is newer than the current clock.");
        var result = new List<Tool>();
        var errors = new List<string>();
        foreach (var tool in definitions.Tools)
        {
            if (tool.Feed == null)
            {
                result.Add(tool);
                continue;
            }

            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(12));
                var old = previous?.Tools.SingleOrDefault(t => t.Id == tool.Id && t.Feed == tool.Feed)
                    ?.Releases.SingleOrDefault();
                var baseline = tool.Releases.Single();
                if (old != null && VersionOrder.Compare(old.Version, baseline.Version) >= 0)
                    baseline = old;
                var item = await feeds.ResolveAsync(tool, limit.Token);
                var order = VersionOrder.Compare(item.Version, baseline.Version);
                if (order is null or < 0) throw new InvalidDataException("Upstream version moved backwards.");

                // Only mutable URLs need re-hashing when the version has not changed.
                Release release;
                if (order == 0 && tool.Feed is not ("oosu10" or "sysinternals"))
                {
                    if (item.Url != baseline.Url || item.Size != null && item.Size != baseline.Size ||
                        item.Hash != null && !item.Hash.Equals(baseline.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Upstream data changed for an existing version.");
                    release = baseline;
                }
                else
                {
                    release = await VerifyPackageAsync(tool, item, limit.Token);
                    Compare(baseline, release);
                }

                Console.WriteLine($"{tool.Id}  {release.Version}  {release.Source}");
                result.Add(WithRelease(tool, release));
            }
            catch (Exception e)
            {
                // Refuse the entire publish if any source is uncertain. Clients keep the prior signed snapshot.
                string message = e.Message.Replace('\r', ' ').Replace('\n', ' ');
                if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
                    Console.Error.WriteLine($"::warning file=catalog/{tool.Id}.json,title={tool.Id} feed requires review::{message.Replace("%", "%25")}");
                errors.Add($"{tool.Id}: {message}");
            }
        }
        if (errors.Count != 0)
            throw new InvalidDataException("Catalog requires review.\n" + string.Join('\n', errors));
        var candidate = new Catalog(revision, result.ToArray());
        Validate(definitions, candidate);
        return candidate;
    }

    private async Task<Release> VerifyPackageAsync(Tool tool, Artifact item, CancellationToken token)
    {
        var uri = new Uri(item.Url);
        if (item.Url != Feeds.Url(tool, item.Version) || !tool.Hosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Host or path changed.");
        var source = tool.Feed == "github" ? SourceKind.GitHub : SourceKind.Publisher;
        var release = new Release(item.Version, source, item.Url, item.Hash, item.Size);
        var temp = Directory.CreateTempSubdirectory("HubCatalog-").FullName;
        try
        {
            // Reuse the app's redirect, hash, path and executable checks. Nothing is launched.
            await using var package = item.Hash == null
                ? await FetchSignedPackageAsync(uri, tool, temp, token)
                : await PackageFile.OpenAsync(client, tool, release, temp, null, new Progress<JobProgress>(), token);
            string exe = package.Name;
            if (tool.Format is PackageFormat.PortableZip or PackageFormat.InstallerZip)
            {
                var payload = Directory.CreateDirectory(Path.Combine(temp, "payload")).FullName;
                await SafeFiles.ExtractAsync(package, payload, token);
                exe = SafeFiles.Find(payload, item.NestedInstaller != null ? [item.NestedInstaller] : tool.Executables);
            }
            if (exe.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            {
                byte[] header = new byte[8];
                await package.ReadExactlyAsync(header, token);
                if (Convert.ToHexString(header) != "D0CF11E0A1B11AE1")
                    throw new InvalidDataException("Invalid Windows Installer file.");
            }
            else SafeFiles.CheckExecutable(exe);
            Authenticode.Check(exe, tool.Publisher);
            if (item.Hash == null)
            {
                package.Position = 0;
                release = release with { Sha256 = Convert.ToHexString(await SHA256.HashDataAsync(package, token)) };
            }
            return release with { Size = package.Length };
        }
        finally { SafeFiles.TryRemove(temp); }
    }

    // Unknown hashes are accepted only from a fixed HTTPS endpoint with redirects disabled.
    // A verified, pinned publisher is mandatory before the resulting digest can be signed.
    private async Task<FileStream> FetchSignedPackageAsync(Uri uri, Tool tool, string temp, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(tool.Publisher))
            throw new InvalidDataException("No publisher or independent hash available.");
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var size = response.Content.Headers.ContentLength;
        if (size is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid package size.");
        var path = Path.Combine(temp, "package" + Path.GetExtension(uri.AbsolutePath));
        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using (var output = File.Open(path, FileMode.CreateNew, FileAccess.Write))
        {
            byte[] buffer = new byte[128 * 1024];
            int n;
            while ((n = await input.ReadAsync(buffer, token)) > 0)
            {
                if (output.Length + n > MaxBytes) throw new InvalidDataException("Oversized package.");
                await output.WriteAsync(buffer.AsMemory(0, n), token);
            }
            if (output.Length == 0 || size.HasValue && output.Length != size)
                throw new InvalidDataException("Incomplete package.");
        }
        return File.OpenRead(path);
    }
}
