using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using Hub.Core;
using Hub.Install;
using Hub.Windows;

namespace Hub.Desktop;

public sealed class ShellViewModel : Observable
{
    private readonly Storage _store;
    private readonly Preferences _prefs;
    private readonly Installer _installer;
    private readonly WinGetProvider _winget = new(Platform.Consent);
    private readonly WindowsDetector _detector = new();
    private readonly CancellationTokenSource _stop = new();
    private Catalog? _catalog;
    private ToolItem[] _items = [];
    private bool _refreshing, _busy, _quick;
    private string _status = "Detecting installed programs…", _query = "", _filter = "All";
    private Section? _section;

    public ShellViewModel(Storage storage)
    {
        _store = storage;
        _prefs = storage.Read();
        _installer = new(storage.Portables);
        _quick = !_prefs.Onboarded;
        Refresh = Command(_ => LoadAsync());
        Home = Command(_ => Navigate(false));
        Setup = Command(_ => Navigate(true));
        SwitchView = Command(value => { _prefs.Grid = (string?)value == "Grid"; Save(); Changed(nameof(Grid)); Changed(nameof(List)); });
        Sort = Command(_ => { Descending = !Descending; Changed(nameof(SortLabel)); Filter(); });
        SelectGroup = Command(value =>
        {
            var group = (ToolGroup)value!;
            bool next = !group.Items.Where(i => i.CanSelect).All(i => i.Selected);
            foreach (var item in group.Items.Where(i => i.CanSelect)) item.Selected = next;
        });
        InstallSelection = Command(_ => EnqueueAsync(_items.Where(i => i.Selected && i.CanSelect).ToArray()));
        Primary = ItemCommand(ActAsync);
        Upgrade = ItemCommand(item => EnqueueAsync([item]));
        SkipVersion = ItemCommand(item =>
        {
            if (item.HasUpdate) _prefs.Skipped[item.Definition.Id] = item.Available!.Version;
            Save(); item.Update(); Filter();
        });
        Restore = Command(_ =>
        {
            _prefs.Skipped.Clear(); Save();
            foreach (var item in _items) item.Update();
            Filter(); Status = "Skipped updates restored.";
        });
        Locate = ItemCommand(LocateFile);
        Unlink = ItemCommand(async item =>
        {
            if (!CanRefresh || !_prefs.Locations.Remove(item.Definition.Id)) return;
            Save();
            await LoadAsync();
        });
        Website = ItemCommand(item => Platform.Website(item.Definition));
        Cancel = ItemCommand(item => item.Cancellation?.Cancel());
    }

    private ActionCommand Command(Action<object?> run) => Command(arg => { run(arg); return Task.CompletedTask; });
    private ActionCommand Command(Func<object?, Task> run) => new(async arg =>
    {
        try { await run(arg); }
        catch (Exception ex) { NotifyError(ex.Message); }
    });
    private ActionCommand ItemCommand(Action<ToolItem> run) => Command(o => run((ToolItem)o!));
    private ActionCommand ItemCommand(Func<ToolItem, Task> run) => Command(o => run((ToolItem)o!));

    public ICommand Refresh { get; }
    public ICommand Home { get; }
    public ICommand Setup { get; }
    public ICommand SwitchView { get; }
    public ICommand Sort { get; }
    public ICommand SelectGroup { get; }
    public ICommand InstallSelection { get; }
    public ICommand Primary { get; }
    public ICommand Upgrade { get; }
    public ICommand SkipVersion { get; }
    public ICommand Restore { get; }
    public ICommand Locate { get; }
    public ICommand Unlink { get; }
    public ICommand Website { get; }
    public ICommand Cancel { get; }

    public bool Quick => _quick;
    public bool Library => !_quick;
    public bool Grid => _prefs.Grid;
    public bool List => !Grid;
    public bool Busy => _busy;
    public bool CanNavigate => !_busy;
    public bool Refreshing => _refreshing;
    public bool CanRefresh => !_busy && !_refreshing;
    public string Status { get => _status; private set { _status = value; Changed(); } }
    public string Title => Quick ? "Quick installation" : "Library";
    public string Subtitle => Quick ? "Choose the utilities you want. You can always add more later." :
        $"{_items.Count(i => i.Installed)} installed    ·    {_items.Count(i => i.HasUpdate)} updates available";
    public string Query { get => _query; set { _query = value; Changed(); Filter(); } }
    public bool Descending { get; private set; }
    public string SortLabel => Descending ? "Z–A" : "A–Z";
    public string[] Filters { get; } = ["All", "Installed", "Not installed", "Updates"];
    public string? StateFilter { get => _filter; set { if (value == null) return; _filter = value; Changed(); Filter(); } }
    public Section[] Sections { get; private set; } = [];
    public Section? CurrentSection
    {
        get => _section;
        set { if (value == null) return; _section = value; Changed(); Filter(); }
    }
    public ToolItem[] Visible { get; private set; } = [];
    public ToolGroup[] Groups { get; private set; } = [];
    public bool NoResults => Visible.Length == 0 && !Refreshing;
    public bool HasSkipped => _prefs.Skipped.Count > 0;
    public bool CanInstall => CanRefresh && _items.Any(i => i.Selected && i.CanSelect);
    public string SelectedLabel
    {
        get
        {
            var selection = _items.Where(i => i.Selected && i.CanSelect).ToList();
            long size = selection.Sum(i => i.Available?.Size ?? 0);
            string suffix = size == 0 ? "" : $"   ·   {size / 1048576d:0.#} MB" + (selection.Any(i => i.Available?.Size == null) ? "+" : "");
            return $"{selection.Count} selected{suffix}";
        }
    }

    public void Shutdown() => _stop.Cancel();
    private void Save()
    {
        try { _store.Save(_prefs); }
        catch (Exception ex) { Status = $"Could not save your preferences. {ex.Message}"; }
    }
    private void NotifyError(string text)
    {
        Status = text;
        if (!_stop.IsCancellationRequested)
            MessageBox.Show(Application.Current.MainWindow, text, Brand.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Navigate(bool quick)
    {
        _quick = quick;
        if (!quick && !_prefs.Onboarded) { _prefs.Onboarded = true; Save(); }
        _section = Sections.FirstOrDefault();
        _query = "";
        _filter = "All";
        foreach (var item in _items) item.Selected = false;
        Filter();
        Update();
    }

    private void Filter()
    {
        var filtered = _items.Where(i => (_section == null || _section == Sections.FirstOrDefault() || i.Category == _section.Name)
            && (string.IsNullOrWhiteSpace(_query) || (i.Name + " " + i.Category + " " + i.Description).Contains(_query.Trim(), StringComparison.OrdinalIgnoreCase))
            && (Quick || _filter switch { "Installed" => i.Installed, "Not installed" => i.Missing, "Updates" => i.HasUpdate, _ => true }));
        Visible = (Descending ? filtered.OrderByDescending(i => i.Name, StringComparer.OrdinalIgnoreCase) :
            filtered.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
        Groups = Visible.GroupBy(i => i.Category).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ToolGroup(g.Key, g.ToArray())).ToArray();
        Changed(nameof(Visible)); Changed(nameof(Groups)); Changed(nameof(NoResults)); Changed(nameof(Subtitle));
        Changed(nameof(HasSkipped)); SelectionChanged();
    }

    private void SelectionChanged()
    {
        foreach (var group in Groups) group.Update();
        Changed(nameof(CanInstall)); Changed(nameof(SelectedLabel));
    }

    private LocalInstall? FindLocal(ToolItem item)
    {
        Tool t = item.Definition;
        item.Linked = false;
        if (_prefs.Locations.TryGetValue(t.Id, out var path) && WindowsDetector.Inspect(t, path) is { } linked)
        {
            item.Linked = true;
            return linked;
        }
        return _installer.Find(t) ?? _detector.Find(t) ?? (path == null ? null : new(null));
    }

    internal static LocalInstall? MergeInstall(LocalInstall? local, LocalInstall? registered)
    {
        if (local is null) return registered;
        if (local.Path == null && registered?.Path != null)
            return registered with { Version = registered.Version ?? local.Version };
        if (registered?.Version == null || local.Managed) return local;
        // Programs and Features sometimes omits build numbers. WinGet maps display
        // versions (e.g. Recuva 1.55) back to the full version in the manifest.
        if (local.Version == null || registered.Version.StartsWith(local.Version + ".", StringComparison.Ordinal))
            return local with { Version = registered.Version };
        return local;
    }

    private async Task<LocalInstall?> RedetectAsync(ToolItem item, CancellationToken token)
    {
        var local = FindLocal(item);
        if (item.Linked || local?.Managed == true || local is { Path: not null, Version: not null }
            || item.Definition.WinGetId == null) return local;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        try { return MergeInstall(local, await _winget.FindInstalledAsync(item.Definition, limit.Token)); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return local; }
    }

    private void SetItems(Catalog catalog, ToolItem[] items)
    {
        _catalog = catalog;
        _items = items;
        Sections = [new("All utilities", items.Length), ..items.GroupBy(i => i.Category)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => new Section(g.Key, g.Count()))];
        _section = Sections.FirstOrDefault(s => s.Name == _section?.Name) ?? Sections[0];
        Changed(nameof(Sections)); Changed(nameof(CurrentSection)); Filter();
    }

    internal async Task DetectAsync(Catalog catalog)
    {
        var selected = _items.Where(i => i.Selected).Select(i => i.Definition.Id).ToHashSet();
        ToolItem[] items = catalog.Tools.Select(t => new ToolItem(t, _prefs, SelectionChanged)).ToArray();
        await Task.Run(() =>
        {
            foreach (var i in items)
            {
                try { i.Local = FindLocal(i); i.Image = Platform.Icon(i.Local?.Path); }
                catch (Exception e) { i.SourceError = e.Message; i.Local = new(null); }
            }
        });
        if (_busy) return;
        SetItems(catalog, items);
        foreach (var item in items.Where(i => i.Missing && !i.External && selected.Contains(i.Definition.Id))) item.Selected = true;
    }

    public async Task LoadAsync()
    {
        if (!CanRefresh) return;
        _refreshing = true; Update();
        try
        {
            var token = _stop.Token;
            var catalog = _catalog ?? _store.ReadCatalog();
            Status = "Checking installed programs…";
            await DetectAsync(catalog);
            Status = "Checking for new versions…";
            _winget.Refresh();
            var remote = _store.FetchCatalogAsync(catalog.Revision, token);
            async Task ScanAsync()
            {
                using var throttle = new SemaphoreSlim(4);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                await Task.WhenAll(_items.Select(async item =>
                {
                    await throttle.WaitAsync(token);
                    try { await ResolveAsync(item, timeout.Token); }
                    finally { throttle.Release(); }
                }));
            }
            await ScanAsync();
            string note = "";
            try
            {
                if (await remote is Catalog next && !_busy)
                {
                    await DetectAsync(next);
                    await ScanAsync();
                }
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { note = "Using bundled catalog."; }
            catch (Exception) when (!token.IsCancellationRequested) { note = "Catalog unavailable or invalid. Using the last trusted copy."; }
            int unavailable = _items.Count(i => !i.External && i.Available == null);
            if (!_busy) Status = $"Checked at {DateTime.Now:HH:mm}.  " + (unavailable > 0 ? $"{unavailable} sources unavailable.  " : "") + note;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) { NotifyError(ex.Message); }
        finally { _refreshing = false; Filter(); Changed(nameof(CanRefresh)); Changed(nameof(Refreshing)); }
    }

    private async Task ResolveAsync(ToolItem item, CancellationToken token)
    {
        Tool tool = item.Definition;
        try
        {
            if (tool.WinGetId != null)
            {
                var state = await _winget.InspectAsync(tool, token);
                if (item.Busy) return;
                if (!item.Linked && MergeInstall(item.Local, state?.Installed) is { } found && found != item.Local)
                {
                    item.Local = found; item.Selected = false;
                    item.Image = Platform.Icon(found.Path);
                    if (StateFilter != "All") Filter();
                }
                item.Available = ReleasePolicy.Select(tool, state?.Available);
            }
        }
        catch (Exception ex) { item.SourceError = ex.Message; }
        finally
        {
            item.Checking = false;
            item.Update(); SelectionChanged(); Changed(nameof(Subtitle));
        }
    }

    private void LocateFile(ToolItem item)
    {
        if (!CanRefresh) { Status = "Wait for the current operation to finish before linking an executable."; return; }
        if (Platform.Locate(item.Definition) is not string path) return;
        _prefs.Locations[item.Definition.Id] = path;
        Save();
        item.Local = FindLocal(item);
        item.Selected = false;
        item.Error = null;
        item.Image = Platform.Icon(item.Local?.Path);
        item.Update(); Filter();
    }

    private async Task ActAsync(ToolItem item)
    {
        if (!item.CanAct) return;
        if (item.NeedsLocation) { LocateFile(item); return; }
        if (item.Installed)
        {
            if (Platform.Matches(item.Definition, item.Local!.Path))
                Platform.Launch(item.Definition, item.Local.Path!);
            else { item.Local = new(null); item.Update(); LocateFile(item); }
            return;
        }
        if (item.OnlineOnly)
        {
            string label = item.External ? "the third-party TechPowerUp download page" : "the publisher's download page";
            if (Platform.Confirm($"Open {label} for {item.Name}?\n\nAfter downloading, choose Locate executable from the menu."))
                Platform.Website(item.Definition);
            return;
        }
        await EnqueueAsync([item]);
    }

    private async Task EnqueueAsync(ToolItem[] choices)
    {
        if (_refreshing) { Status = "Wait for the version check to finish."; return; }
        if (_busy) { Status = "Wait for the current queue to finish."; return; }
        if (choices.Length == 0 || choices.Any(i => i.Busy || i.Available == null || (i.Installed && !i.HasUpdate))) return;
        if (choices.Length == 1 && choices[0] is { Installed: true } existing &&
            (existing.Linked || existing.Definition.Portable != existing.Local!.Managed))
        {
            if (Platform.Confirm($"This installation is managed outside {Brand.Name}. Open its download page to update it in place?"))
                Platform.Website(existing.Definition);
            return;
        }

        string description = choices.Length == 1
            ? $"{(choices[0].Installed ? "Update" : "Install")} {choices[0].Name} {choices[0].VersionText} using {choices[0].SourceLabel}?"
            : $"Install {choices.Length} selected utilities?";
        if (!Platform.Confirm(description + "\n\nInstallers may request administrator permission, required dependencies or license acceptance.")) return;
        _busy = true;
        foreach (var item in choices)
        {
            item.Selected = false;
            item.Job = new("Queued");
            item.Cancellation = new();
            item.Error = null;
            item.Update();
        }
        Navigate(false);
        int failed = 0, cancelled = 0;
        try
        {
            foreach (var item in choices)
            {
                Status = $"Working on {item.Name}…";
                try { await InstallOneAsync(item, item.Cancellation!.Token); }
                catch (OperationCanceledException) { cancelled++; }
                catch (Exception ex) { item.Error = ex.Message; failed++; }
                finally
                {
                    item.Job = null; item.Cancellation?.Dispose(); item.Cancellation = null;
                    item.Update(); Filter();
                }
            }
        }
        finally
        {
            _busy = false;
            Status = $"{choices.Length - failed - cancelled} completed    ·    {failed} failed    ·    {cancelled} canceled";
            Update();
        }
    }

    private async Task InstallOneAsync(ToolItem item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Tool tool = item.Definition;
        Release release = item.Available!;
        var progress = new Progress<JobProgress>(job =>
        {
            if (item.Cancellation?.Token == token) { item.Job = job; item.Update(); }
        });
        var local = await Task.Run(async () =>
        {
            var found = await RedetectAsync(item, token);
            if (found == null ? item.Installed : found.Path == null || !item.Installed || found.Managed != tool.Portable ||
                VersionOrder.Compare(release.Version, found.Version) is not > 0)
                throw new InvalidOperationException("The installation has changed. Refresh the library before updating.");
            if (release.Source == SourceKind.WinGet && !tool.Portable)
            {
                await _winget.InstallAsync(tool, release, item.Installed, progress, Platform.Consent, token);
            }
            else
            {
                var result = await _installer.InstallAsync(tool, release, dir =>
                    _winget.DownloadAsync(tool, release, dir, progress, Platform.Consent, token), progress, token);
                if (result != null) return result;
            }
            _winget.Refresh();
            return await RedetectAsync(item, CancellationToken.None);
        }, token);
        item.Local = local ?? new(null);
        item.Image = Platform.Icon(item.Local.Path);
        _prefs.Skipped.Remove(tool.Id);
        Save();
    }
}
