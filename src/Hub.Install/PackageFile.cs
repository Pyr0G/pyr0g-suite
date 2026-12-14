using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using Hub.Core;

namespace Hub.Install;

internal static class PackageFile
{
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;
    private static readonly ProductInfoHeaderValue DownloadAgent = UserAgent();

    internal static ProductInfoHeaderValue UserAgent(string suffix = "")
    {
        var assembly = typeof(PackageFile).Assembly;
        var name = assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product.Replace(' ', '-');
        return new(name + suffix, assembly.GetName().Version!.ToString(3));
    }

    internal static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    });

    public static async Task<FileStream> OpenAsync(HttpClient client, Tool tool, Release release,
        string directory, Func<string, Task<string>>? winGetDownload, IProgress<JobProgress> progress, CancellationToken token)
    {
        var winget = release.Source == SourceKind.WinGet;
        if ((!winget || release.Sha256 is not null) &&
            (release.Sha256?.Length != 64 || !release.Sha256.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("A verified SHA-256 digest is required for this download.");
        if (release.Size is <= 0 or > MaxBytes)
            throw new InvalidDataException("Invalid package size.");

        progress.Report(new("Downloading"));
        string path;
        if (winget && winGetDownload is not null && tool.UseWinGet && !string.IsNullOrWhiteSpace(tool.WinGetId))
            path = await winGetDownload(directory).ConfigureAwait(false);
        else if (release.Source is SourceKind.GitHub or SourceKind.Publisher)
            path = await DownloadAsync(client, tool, release, directory, progress, token).ConfigureAwait(false);
        else
            throw new InvalidOperationException("No verified download is configured for this source.");

        token.ThrowIfCancellationRequested();
        path = SafeFiles.CheckFile(directory, path);
        progress.Report(new("Verifying download"));

        // Keep this handle open through extraction or execution so the verified bytes cannot be replaced.
        var input = File.OpenRead(path);
        try
        {
            if (input.Length is <= 0 or > MaxBytes || (release.Size is long size && size != input.Length))
                throw new InvalidDataException("Downloaded file size does not match the catalog.");
            // A WinGet download is already verified against its exact package manifest by WinGet.
            if (release.Sha256 is not null)
            {
                var hash = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
                if (!hash.AsSpan().SequenceEqual(Convert.FromHexString(release.Sha256)))
                    throw new InvalidDataException("Downloaded file failed SHA-256 verification. Refresh the catalog and retry.");
                input.Position = 0;
            }
            return input;
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    private static async Task<string> DownloadAsync(HttpClient client, Tool tool, Release release,
        string directory, IProgress<JobProgress> progress, CancellationToken token)
    {
        if (!Uri.TryCreate(release.Url, UriKind.Absolute, out var url))
            throw new InvalidDataException("The catalog has no valid download URL.");
        var suffix = tool.Format switch
        {
            PackageFormat.PortableZip or PackageFormat.InstallerZip => ".zip",
            PackageFormat.PortableApps => ".paf.exe",
            PackageFormat.Installer when (tool.InstallerFile ?? url.AbsolutePath)
                .EndsWith(".msi", StringComparison.OrdinalIgnoreCase) => ".msi",
            _ => ".exe"
        };
        var path = Path.Combine(directory, "package" + suffix);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            for (int hop = 0; hop <= 5; hop++)
            {
                if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length > 0 ||
                    !tool.Hosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("Download or redirect host is not approved for this program.");
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.Add(DownloadAgent);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                    limit.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (response.Headers.Location is not Uri location)
                        throw new InvalidDataException("Download redirect has no destination.");
                    url = new Uri(url, location);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                var length = response.Content.Headers.ContentLength;
                if (length is <= 0 or > MaxBytes || (release.Size.HasValue && length.HasValue && length != release.Size))
                    throw new InvalidDataException("Unexpected download size.");
                var total = release.Size ?? length;
                await using var source = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[128 * 1024];
                int count, last = -1;
                while ((count = await source.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
                {
                    if (output.Position + count > (total ?? MaxBytes))
                        throw new InvalidDataException("Download exceeds the allowed size.");
                    await output.WriteAsync(buffer.AsMemory(0, count), limit.Token).ConfigureAwait(false);
                    if (total is not long expected) continue;
                    int percent = (int)(100 * output.Position / expected);
                    if (percent == last) continue;
                    last = percent;
                    progress.Report(new("Downloading", percent));
                }
                return path;
            }
            throw new InvalidDataException("Download exceeded the redirect limit.");
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Download timed out. Check your connection and retry.", ex);
        }
    }
}
