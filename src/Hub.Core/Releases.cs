using System.Text.RegularExpressions;

namespace Hub.Core;

public static partial class VersionOrder
{
    // Component comparison also supports release dates and single-number builds.
    // Unknown or prerelease strings must not become upgrade candidates.
    [GeneratedRegex(@"^[vV]?\d{1,15}([.\-_]\d{1,15}){0,7}$", RegexOptions.CultureInvariant)]
    private static partial Regex Stable();

    private static long[]? Parts(string? value)
    {
        string v = value?.Trim() ?? "";
        if (!Stable().IsMatch(v)) return null;
        return v.TrimStart('v','V').Split('.', '-', '_').Select(long.Parse).ToArray();
    }

    public static int? Compare(string? a, string? b)
    {
        var left = Parts(a);
        var right = Parts(b);
        if (left is null || right is null) return null;
        for (int i = 0; i < Math.Max(left.Length, right.Length); ++i)
        {
            int order = left.ElementAtOrDefault(i).CompareTo(right.ElementAtOrDefault(i));
            if (order != 0) return order;
        }
        return 0;
    }
}

public static class ReleasePolicy
{
    public static Release? Select(Tool tool, Release? winget = null)
    {
        if (tool.Format == PackageFormat.Manual) return null;
        Release? best = null;
        foreach (var r in tool.Releases.Append(winget))
        {
            if (r is null || VersionOrder.Compare(r.Version, "0") is not > 0) continue;
            if (r.Source == SourceKind.WinGet && (!tool.UseWinGet || tool.WinGetId == null ||
                tool.StableVersion != null && VersionOrder.Compare(r.Version, tool.StableVersion) != 0)) continue;
            var order = VersionOrder.Compare(r.Version, best?.Version);
            if (best == null || order > 0 || (order == 0 && r.Source == SourceKind.WinGet))
                best = r;
        }
        return best;
    }

    public static bool ShowUpdate(string? installed, Release? available, string? skipped) =>
        available != null && VersionOrder.Compare(available.Version, installed) > 0 &&
        VersionOrder.Compare(available.Version, skipped) != 0;
}

public sealed class Preferences
{
    public bool Onboarded { get; set; }
    public bool Grid { get; set; }
    public Dictionary<string, string> Skipped { get; set; } = new();
    public Dictionary<string, string> Locations { get; set; } = new();
}

public static class AtomicFile
{
    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
}
