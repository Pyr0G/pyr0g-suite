using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hub.Core;

public enum PackageFormat { Installer, PortableExe, PortableZip, InstallerZip, PortableApps, Manual }
public enum SourceKind { WinGet, GitHub, Publisher, Manual }
public enum LaunchKind { App, Console, Sysinternals, Amd }

public sealed record Tool
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Category { get; init; }
    public required string Description { get; init; }
    public required string Website { get; init; }
    public required PackageFormat Format { get; init; }
    public required string[] Executables { get; init; } // allowed file names, primary first
    public string[] RegistryNames { get; init; } = []; // display names
    public string[] Paths { get; init; } = []; // full paths with environment placeholders
    public string? WinGetId { get; init; }
    public bool UseWinGet { get; init; } = true; // false for detection-only ids
    public string? StableVersion { get; init; } // constrain WinGet when stable and preview share an ID
    public LaunchKind Launch { get; init; }
    public string[] Hosts { get; init; } = []; // exact approved download and redirect hosts
    public string? Publisher { get; init; } // required Authenticode signer simple name when specified
    public string? Feed { get; init; } // resolver key in catalog tooling
    public string? InstallerFile { get; init; } // zip installer filename
    public Release[] Releases { get; init; } = [];
    [JsonIgnore] public bool Portable => Format is PackageFormat.PortableExe or PackageFormat.PortableZip or PackageFormat.PortableApps;
}

public sealed record Release(string Version, SourceKind Source, string? Url = null, string? Sha256 = null, long? Size = null);
public sealed record LocalInstall(string? Path, string? Version = null, bool Managed = false);
public sealed record JobProgress(string Stage, double? Percent = null, bool CanCancel = true); // percent 0-100
public sealed record Catalog(long Revision, Tool[] Tools);

public static class HubJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
}
