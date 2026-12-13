using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using Hub.Core;

namespace Hub.Desktop;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new(name));
    internal void Update() => Changed(string.Empty);
}

public sealed class ActionCommand(Action<object?> run) : ICommand
{
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => run(parameter);
    public event EventHandler? CanExecuteChanged { add { } remove { } }
}

public sealed record Section(string Name, int Count)
{
    public string Icon => Name switch
    {
        "Benchmark" => "\uE9D9", "Config" => "\uE713", "CPU" => "\uE950",
        "Debug" => "\uEBE8", "Drive" => "\uEDA2", "GPU" => "\uE7F4", "Memory" => "\uE964",
        "Monitor" => "\uE9D2", "Transfer" => "\uE8AB", "XOC" => "\uE945",
        "SysinternalsSuite" => "\uE90F", _ => "\uECA5"
    };
    public string Label => Name == "SysinternalsSuite" ? "Sysinternals" : Name;
}

public sealed class ToolGroup(string name, ToolItem[] items) : Observable
{
    public string Label { get; } = new Section(name, items.Length).Label;
    public ToolItem[] Items => items;
    public bool Selectable => items.Any(i => i.CanSelect);
    public string ToggleLabel => items.Where(i => i.CanSelect).All(i => i.Selected) ? "Clear" : "Select all";
}

public sealed class ToolItem(Tool tool, Preferences prefs, Action selectionChanged) : Observable
{
    public Tool Definition { get; } = tool;
    public string Name => Definition.Name;
    public string Description => Definition.Description;
    public string Category => Definition.Category;
    public LocalInstall? Local { get; set; }
    public Release? Available { get; set; } = ReleasePolicy.Select(tool);
    public bool Linked { get; set; }
    public bool CanUnlink => prefs.Locations.ContainsKey(Definition.Id);
    public ImageSource? Image { get; set; }
    public bool HasImage => Image != null;
    public bool Installed => Local != null;
    public bool Missing => !Installed;
    public bool NeedsLocation => Installed && string.IsNullOrEmpty(Local?.Path);
    public bool External => Definition.Format == PackageFormat.Manual;
    public bool HasUpdate => !NeedsLocation && ReleasePolicy.ShowUpdate(Local?.Version, Available, prefs.Skipped.GetValueOrDefault(Definition.Id));
    public bool Download => Missing && Available != null;
    public bool OnlineOnly => Missing && Available == null;
    public bool CanSelect => Download && !Checking && Job == null;
    public string SourceLabel => External ? "TechPowerUp · third party" :
        Available?.Source.ToString() ?? (Checking ? "Checking releases…" : "Publisher website");
    public string InstalledText => Installed ? Local?.Version ?? "Detected" : "—";
    public string VersionText => Available?.Version ?? (Checking && !External ? "…" : "—");
    public string Detail => Installed ? "Installed  " + InstalledText + (HasUpdate ? "    →    " + VersionText : "")
        : Available != null ? "v" + VersionText + "    ·    " + SourceLabel : SourceLabel;
    public string Size => Available?.Size is long bytes ? $"{bytes / 1048576d:0.#} MB" : "";
    public string SetupDetail => Installed ? (NeedsLocation ? "Locate executable" : "Installed") :
        OnlineOnly ? SourceLabel : "v" + VersionText + (string.IsNullOrEmpty(Size) ? "" : "    ·    " + Size);
    public string Primary => NeedsLocation ? "Locate" : Installed ? "Launch" : Error != null ? "Retry" :
        OnlineOnly ? Checking && !External ? "Checking" : "Website" : "Download";
    public string PrimaryIcon => NeedsLocation ? "\uE8E5" : Installed ? "\uE768" :
        Error != null ? "\uE72C" : OnlineOnly ? "\uE8A7" : "\uE896";
    public bool CanAct => !Busy && (!OnlineOnly || !Checking || External);
    public bool Busy => Job != null;
    public bool CanCancel => Job?.CanCancel == true;
    public bool Pulsing => Job?.Percent == null;
    public string JobText => Job is {Percent: double p} ? $"{Job.Stage}  {p:0}%" : Job?.Stage ?? "";
    public bool Checking { get; set; } = true;
    public JobProgress? Job { get; set; }
    public string? Error { get; set; }
    public bool Failed => Error != null;
    public CancellationTokenSource? Cancellation { get; set; }
    public string? SourceError { get; set; }
    public string Hint => Error ?? SourceError ?? $"{Name}\n{Definition.Description}\n{SourceLabel}";
    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; Changed(); selectionChanged(); }
    }

    public string Monogram => Definition.Id switch
    {
        "sysinternals" => "SI", "revo-registry-cleaner" => "RC", "revo-uninstaller" => "RU",
        "oosu10" => "O&O", "amdvbflash" => "VB", "nvflash" => "NV", "testdisk" => "TD",
        _ => Initials(Name)
    };

    private static string Initials(string name)
    {
        var letters = new string(name.Where(char.IsUpper).Take(2).ToArray());
        return letters.Length == 2 ? letters : name[..Math.Min(name.Length, 2)];
    }

    private static readonly string[] Colors = ["#92C6FF", "#B6A1FF", "#7DD9BA", "#F8BB89", "#E0A2D1", "#7FD9DF"];
    private string Tint => Colors[Definition.Id.Sum(c => c) % Colors.Length];
    public string Foreground => Tint;
    public string Background => "#18" + Tint[1..];
}
