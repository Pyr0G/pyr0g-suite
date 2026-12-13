using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security;
using System.Text.RegularExpressions;
using Hub.Core;
using Microsoft.Win32;

namespace Hub.Windows;

/// <summary>Offline detection. Never executes an uninstall string, icon command or installer.</summary>
public sealed partial class WindowsDetector
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly RegistryHive[] Hives = [RegistryHive.CurrentUser, RegistryHive.LocalMachine];
    private static readonly RegistryView[] Views = [RegistryView.Registry64, RegistryView.Registry32];

    public LocalInstall? Find(Tool tool)
    {
        LocalInstall? registered = null;
        if (tool.RegistryNames.Length != 0)
        {
            foreach (var hive in Hives)
            foreach (var view in Views)
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var programs = root.OpenSubKey(Uninstall);
                    if (programs is null) continue;
                    foreach (var name in programs.GetSubKeyNames())
                    {
                        try
                        {
                            using var entry = programs.OpenSubKey(name);
                            if (entry?.GetValue("DisplayName") is not string title || !Matches(tool, title))
                                continue;
                            string? location = entry.GetValue("InstallLocation") as string;
                            string? icon = entry.GetValue("DisplayIcon") as string;
                            if (PaidEdition(tool, location) || PaidEdition(tool, icon)) continue;
                            string? version = ValidVersion(entry.GetValue("DisplayVersion") as string);
                            var found = FromLocation(tool, location, version)
                                ?? Inspect(tool, IconPath(icon), version);
                            if (found != null) return found;
                            registered ??= new LocalInstall(null, version);
                        }
                        catch (Exception ex) when (Inaccessible(ex)) { /* Entry removed or restricted. */ }
                    }
                }
                catch (Exception ex) when (Inaccessible(ex)) { /* Continue with the other view. */ }
            }
        }

        foreach (var path in tool.Paths)
            if (Inspect(tool, path, registered?.Version) is { } found) return found;
        return registered;
    }

    // Keep an exact product name boundary. A broad prefix such as "Revo Uninstaller"
    // would otherwise pick up the separately licensed Pro edition.
    internal static bool Matches(Tool tool, string displayName)
    {
        string title = displayName.Trim();
        return !PaidEdition(tool, title) && tool.RegistryNames.Any(name =>
            !string.IsNullOrWhiteSpace(name) && title.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && VersionSuffix().IsMatch(title[name.Length..]));
    }

    [GeneratedRegex(@"^(?:\s+(?:(?:version\s+|v)?[0-9]+(?:[._-][0-9]+)*|\(?(?:x86|x64|(?:32|64)[ -]?bit)\)?))*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionSuffix();

    [GeneratedRegex(@"(?:^|[\s\\/_-]|Uninstaller|Unin|Cleaner|OOSU(?:10)?|ShutUp10)(?:pro(?:fessional)?|premium)(?:$|[\s\\/_\d.-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PaidLabel();

    internal static bool PaidEdition(Tool tool, string? text) =>
        text != null && tool.WinGetId is ("RevoUninstaller.RevoUninstaller"
            or "RevoUninstaller.RevoRegistryCleaner" or "OO-Software.ShutUp10")
            && PaidLabel().IsMatch(text);

    private static string? IconPath(string? icon)
    {
        if (icon == null) return null;
        int comma = icon.LastIndexOf(',');
        return comma >= 0 && int.TryParse(icon.AsSpan(comma + 1), out _) ? icon[..comma] : icon;
    }

    internal static LocalInstall? FromLocation(Tool tool, string? location, string? version)
    {
        if (string.IsNullOrWhiteSpace(location)) return null;
        string folder = location.Trim().Trim('"');
        if (folder.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Inspect(tool, folder, version);
        foreach (var fileName in tool.Executables)
            if (Inspect(tool, Path.Combine(folder, fileName), version) is { } found) return found;
        return null;
    }

    /// <summary>Validate a candidate without invoking it. Reject arguments, remote paths and non-app files.</summary>
    public static LocalInstall? Inspect(Tool tool, string? candidate, string? version = null)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        try
        {
            string path = Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(path) || path[1] != ':' || path.AsSpan(2).Contains(':')
                || !tool.Executables.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
                return null;
            path = Path.GetFullPath(path);
            if (PaidEdition(tool, path) || !File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            using var image = new PEReader(stream);
            var header = image.PEHeaders.CoffHeader;
            if (image.PEHeaders.PEHeader == null || header.Machine is not (Machine.I386 or Machine.Amd64) ||
                !header.Characteristics.HasFlag(Characteristics.ExecutableImage) ||
                header.Characteristics.HasFlag(Characteristics.Dll)) return null;
            var info = FileVersionInfo.GetVersionInfo(path);
            if (PaidEdition(tool, info.ProductName) || PaidEdition(tool, info.FileDescription)) return null;
            var display = ValidVersion(version) ?? ValidVersion(info.ProductVersion) ?? ValidVersion(info.FileVersion);
            string raw = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
            if (display != null && raw.StartsWith(display + ".", StringComparison.Ordinal) &&
                VersionOrder.Compare(raw, display) > 0) display = raw;
            return new(path, display);
        }
        catch (Exception ex) when (Inaccessible(ex) || ex is BadImageFormatException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static string? ValidVersion(string? value) =>
        VersionOrder.Compare(value, "0") is > 0 ? value!.Trim() : null;

    private static bool Inaccessible(Exception ex) =>
        ex is IOException or SecurityException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
