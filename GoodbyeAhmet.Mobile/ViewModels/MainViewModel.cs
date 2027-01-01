using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GoodbyeAhmet.Mobile.Core;
using GoodbyeAhmet.Mobile.Platforms.Android;
using GoodbyeAhmet.Mobile.Services;

namespace GoodbyeAhmet.Mobile.ViewModels;

/// <summary>State and actions of the single page. Settings apply as they are changed.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    public sealed record ProfileItem(BypassProfile Profile, string Name)
    {
        public override string ToString() => Name;
    }

    private static LocalizationService Loc => LocalizationService.Instance;

    private readonly SettingsService _settings;
    private readonly DnsBlocklistService _blocklist;
    private readonly IDispatcherTimer _clock;
    private readonly IDispatcherTimer _applyLater;
    private UpdateService.UpdateInfo? _update;
    private bool _wantConnected;
    private bool _refreshing;

    /// <summary>A short message for the user.</summary>
    public event Action<string>? Notified;

    public RoomViewModel Room { get; }

    public MainViewModel(SettingsService settings, DnsBlocklistService blocklist, RoomViewModel room)
    {
        (_settings, _blocklist, Room) = (settings, blocklist, room);
        Room.Notified += message => Notified?.Invoke(message);
        var dispatcher = Application.Current!.Dispatcher;
        _clock = dispatcher.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.Tick += (_, _) => OnPropertyChanged(nameof(StatusDetail));
        _applyLater = dispatcher.CreateTimer();
        _applyLater.Interval = TimeSpan.FromMilliseconds(900);
        _applyLater.IsRepeating = false;
        _applyLater.Tick += (_, _) => { if (Vpn.Status != VpnStatus.Off) Vpn.Start(Platform.AppContext); };

        Vpn.Changed += () => dispatcher.Dispatch(OnVpnChanged);
        Vpn.Failed += key => dispatcher.Dispatch(() => Notified?.Invoke(Loc[key]));
        Loc.PropertyChanged += (_, _) => OnLanguageChanged();
        _profiles = BuildProfiles();
        OnVpnChanged();
        Task.Run(() =>
        {
            _blocklist.LoadFromCache();
            dispatcher.Dispatch(() => OnPropertyChanged(nameof(HasBlocklist)));
        });
    }

    // ---- Connection ---------------------------------------------------------

    public bool IsConnected => Vpn.Status == VpnStatus.On;
    public bool IsBusy => Vpn.Status == VpnStatus.Connecting || _wantConnected || FinderProfile != null;
    public bool CanFind => FinderProfile == null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(CanFind), nameof(StatusTitle), nameof(StatusDetail))]
    [NotifyCanExecuteChangedFor(nameof(FindProfileCommand), nameof(ToggleCommand))]
    private BypassProfile? _finderProfile;

    public string StatusTitle => FinderProfile != null ? Loc["FinderTitle"]
        : IsConnected ? Loc["Connected"] : IsBusy ? Loc["Connecting"] : Loc["Disconnected"];

    public string StatusDetail
    {
        get
        {
            if (FinderProfile is { } testing) return NameOf(testing);
            if (!IsConnected) return IsBusy ? NameOf(_settings.Profile) : Loc["PressToConnect"];
            var time = DateTime.Now - Vpn.Since;
            var text = Loc.Get("ConnectedFor", time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : $"{time:m\\:ss}");
            return Vpn.BlockedQueries?.Invoke() is > 0 and var blocked ? $"{text}\n{Loc.Get("QueriesBlocked", blocked.ToString("N0"))}" : text;
        }
    }

    [RelayCommand(CanExecute = nameof(CanFind))]
    private async Task ToggleAsync()
    {
        if (Vpn.Status != VpnStatus.Off) { Vpn.Stop(Platform.AppContext); return; }
        await ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        if (_wantConnected) return;
        if (Validate() is { } problem) { Notified?.Invoke(problem); return; }
        _wantConnected = true;
        RefreshStatus();
        try
        {
            if (!await Vpn.RequestPermissionAsync()) { Notified?.Invoke(Loc["VpnDenied"]); return; }
            // Only affects whether the notification is visible, so the answer does not matter.
            if (OperatingSystem.IsAndroidVersionAtLeast(33)) await Permissions.RequestAsync<Permissions.PostNotifications>();
            Vpn.Start(Platform.AppContext);
        }
        finally
        {
            _wantConnected = false;
            RefreshStatus();
        }
    }

    public async Task OnFirstAppearedAsync()
    {
        if (_settings.ActivateOnStart && Vpn.Status == VpnStatus.Off) await ConnectAsync();
        if (_settings.CheckForUpdates) await CheckUpdateAsync(quiet: true);
    }

    private void OnVpnChanged()
    {
        if (IsConnected) _clock.Start(); else _clock.Stop();
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(StatusTitle));
        OnPropertyChanged(nameof(StatusDetail));
    }

    /// <summary>Returns what is wrong with the settings, or null.</summary>
    private string? Validate()
    {
        if (!SettingsService.TryParseDns(_settings.CustomDns, out _)) return Loc["ValidationDns"];
        if (_settings.TargetedMode && SettingsService.ParseSites(_settings.TargetSites).Count == 0) return Loc["ValidationTargets"];
        return null;
    }

    /// <summary>Reconnects with the new settings once the user stops changing them.</summary>
    private void Apply()
    {
        _applyLater.Stop();
        if (Vpn.Status != VpnStatus.Off && Validate() == null) _applyLater.Start();
    }

    // ---- Profiles -----------------------------------------------------------

    private List<ProfileItem> _profiles;
    public List<ProfileItem> Profiles => _profiles;

    private static List<ProfileItem> BuildProfiles() => [.. BypassProfile.All.Select(p => new ProfileItem(p, NameOf(p)))];
    private static string NameOf(BypassProfile p) => Loc["Profile_" + p.Key];

    public ProfileItem? SelectedProfile
    {
        get => _profiles.First(p => p.Profile == _settings.Profile);
        set
        {
            // The picker clears its selection while its list is replaced.
            if (value == null || _refreshing || value.Profile == _settings.Profile) return;
            _settings.ProfileKey = value.Profile.Key;
            OnPropertyChanged();
            Apply();
        }
    }

    [RelayCommand(CanExecute = nameof(CanFind))]
    private async Task FindProfileAsync()
    {
        FinderProfile = BypassProfile.All[0];
        try
        {
            var progress = new Progress<BypassProfile>(p => { if (FinderProfile != null) FinderProfile = p; });
            var dns = _settings.DnsServers;
            var (best, score) = await Task.Run(() => ProfileFinder.FindAsync(dns, progress, Log.Write));
            FinderProfile = null;
            if (score == 0) { Notified?.Invoke(Loc["FinderNone"]); return; }
            SelectedProfile = _profiles.First(p => p.Profile == best);
            Notified?.Invoke(Loc.Get("FinderDone", NameOf(best), score, ProfileFinder.MaxScore));
        }
        finally { FinderProfile = null; }
        if (Vpn.Status == VpnStatus.Off) await ConnectAsync();
    }

    // ---- Settings -----------------------------------------------------------

    public bool StartOnBoot { get => _settings.StartOnBoot; set { _settings.StartOnBoot = value; OnPropertyChanged(); if (value) _ = Vpn.RequestPermissionAsync(); } }
    public bool ActivateOnStart { get => _settings.ActivateOnStart; set { _settings.ActivateOnStart = value; OnPropertyChanged(); } }
    public bool CheckForUpdates { get => _settings.CheckForUpdates; set { _settings.CheckForUpdates = value; OnPropertyChanged(); } }

    public bool AdBlockEnabled { get => _settings.AdBlockEnabled; set => Change(_settings.AdBlockEnabled, value, v => _settings.AdBlockEnabled = v); }
    public bool TargetedMode { get => _settings.TargetedMode; set => Change(_settings.TargetedMode, value, v => _settings.TargetedMode = v); }
    public string TargetSites { get => _settings.TargetSites; set => Change(_settings.TargetSites, value ?? "", v => _settings.TargetSites = v); }
    public string CustomDns
    {
        get => _settings.CustomDns;
        set { Change(_settings.CustomDns, value ?? "", v => _settings.CustomDns = v); OnPropertyChanged(nameof(IsDnsInvalid)); }
    }
    public bool IsDnsInvalid => !SettingsService.TryParseDns(CustomDns, out _);

    private void Change<T>(T old, T value, Action<T> save, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(old, value)) return;
        save(value);
        OnPropertyChanged(name);
        Apply();
    }

    public IReadOnlyList<LocalizationService.Language> Languages => LocalizationService.Languages;
    public LocalizationService.Language? SelectedLanguage
    {
        get => Languages.First(l => l.Code == _settings.Language);
        set
        {
            if (value == null || value.Code == _settings.Language) return;
            _settings.Language = value.Code;
            Loc.Load(value.Code);
        }
    }

    private void OnLanguageChanged()
    {
        _refreshing = true;
        _profiles = BuildProfiles();
        OnPropertyChanged(nameof(Profiles));
        _refreshing = false;
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void Reset()
    {
        _settings.ResetAll();
        _blocklist.Clear();
        OnPropertyChanged(string.Empty);
        Apply();
        Notified?.Invoke(Loc["SettingsReset"]);
    }

    [RelayCommand]
    private static Task ShareLogAsync()
    {
        Log.Write($"Version {UpdateService.CurrentVersion}, Android {DeviceInfo.VersionString}, {DeviceInfo.Manufacturer} {DeviceInfo.Model}");
        return Share.Default.RequestAsync(new ShareFileRequest("Goodbye Ahmet", new ShareFile(Log.FilePath, "text/plain")));
    }

    // ---- Extra blocklist ----------------------------------------------------

    public string BlocklistUrl { get => _settings.AdBlockListUrl; set { _settings.AdBlockListUrl = value ?? ""; OnPropertyChanged(); } }
    public bool HasBlocklist => _blocklist.DomainCount > 0;

    [RelayCommand]
    private async Task LoadBlocklistAsync()
    {
        try
        {
            var count = await _blocklist.LoadFromUrlAsync(BlocklistUrl.Trim());
            Notified?.Invoke(Loc.Get("ListLoaded", count.ToString("N0")));
            if (AdBlockEnabled) Apply(); else AdBlockEnabled = true;
        }
        catch (Exception e)
        {
            Log.Write($"Blocklist: {e.Message}");
            Notified?.Invoke(Loc.Get("ListFailed", e.Message));
        }
        OnPropertyChanged(nameof(HasBlocklist));
    }

    [RelayCommand]
    private void RemoveBlocklist()
    {
        _blocklist.Clear();
        OnPropertyChanged(nameof(HasBlocklist));
        Apply();
    }

    // ---- Apps that skip the VPN ---------------------------------------------

    [ObservableProperty] private List<AppItem>? _apps;
    public string ExcludedCount => _settings.ExcludedApps.Count is > 0 and var n ? Loc.Get("ExcludedCount", n) : "";

    public async Task LoadAppsAsync()
    {
        var excluded = _settings.ExcludedApps;
        Apps ??= await Task.Run(() => InstalledApps.Load(excluded, OnAppToggled));
    }

    private void OnAppToggled(AppItem app)
    {
        var excluded = _settings.ExcludedApps;
        if (app.IsExcluded) excluded.Add(app.Package); else excluded.Remove(app.Package);
        _settings.ExcludedApps = excluded;
        OnPropertyChanged(nameof(ExcludedCount));
        Apply();
    }

    // ---- Updates ------------------------------------------------------------

    public string VersionText => $"Goodbye Ahmet {UpdateService.CurrentVersion}";

    [ObservableProperty] private bool _isUpdateVisible;
    [ObservableProperty] private string _updateText = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool _isDownloading;
    [ObservableProperty] private double _updateProgress;
    private bool CanInstall => !IsDownloading;

    [RelayCommand]
    private Task CheckNowAsync() => CheckUpdateAsync(quiet: false);

    private async Task CheckUpdateAsync(bool quiet)
    {
        try
        {
            _update = await UpdateService.CheckAsync();
            if (_update != null)
            {
                UpdateText = Loc.Get("UpdateAvailable", _update.Version);
                IsUpdateVisible = true;
            }
            if (!quiet) Notified?.Invoke(_update != null ? UpdateText : Loc["UpToDate"]);
        }
        catch (Exception e)
        {
            Log.Write($"Update check: {e.Message}");
            if (!quiet) Notified?.Invoke(Loc.Get("UpdateFailed", e.Message));
        }
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallUpdateAsync()
    {
        if (_update == null) return;
        (IsDownloading, UpdateProgress) = (true, 0);
        UpdateText = Loc.Get("UpdateDownloading", _update.Version);
        try
        {
            var path = await UpdateService.DownloadAsync(_update, new Progress<double>(p => UpdateProgress = p));
            if (await Installer.InstallAsync(path, interactive: true) is { } error) Notified?.Invoke(Loc.Get("UpdateFailed", error));
        }
        catch (Exception e)
        {
            Log.Write($"Update: {e}");
            Notified?.Invoke(Loc.Get("UpdateFailed", e.Message));
        }
        finally
        {
            IsDownloading = false;
            UpdateText = Loc.Get("UpdateAvailable", _update.Version);
        }
    }
}
