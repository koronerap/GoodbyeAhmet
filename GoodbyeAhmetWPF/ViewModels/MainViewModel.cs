using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GoodbyeAhmetWPF.Models;
using GoodbyeAhmetWPF.Services;
using ToolTipIcon = System.Windows.Forms.ToolTipIcon;

namespace GoodbyeAhmetWPF.ViewModels
{
    public sealed class MainViewModel : ViewModelBase, IDisposable
    {
        private const int MaxRestartsPerWindow = 3;
        private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);

        private readonly SettingsService _settingsService = new();
        private readonly GoodbyeDpiService _dpi = new();
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer _clock;
        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _updateTimer;

        private string _activeArguments = "";
        private DateTime _connectedAt;
        private bool _wantRunning;
        private int _restartAttempts;
        private DateTime _restartWindowStart;
        private bool _autostartApplied;
        private bool _disposed;

        private UpdateService.UpdateInfo? _update;
        private string? _stagedUpdate;

        public MainViewModel()
        {
            _settingsService.Load();
            LocalizationService.Instance.CurrentLanguage = Settings.Language;
            _autostartApplied = Settings.LaunchOnStart;
            _dpi.UnexpectedExit += OnUnexpectedExit;
            Room = new RoomViewModel(new RoomService(), () => Settings, () => TrySave(), ShowToast);

            Presets = new ObservableCollection<Preset>(PresetService.GetPresets());
            foreach (var custom in PresetImportExportService.LoadCustom()) Presets.Add(Starred(custom));
            _selectedPreset = Presets.FirstOrDefault(Settings.Matches);

            ToggleCommand = new RelayCommand(async _ => await ToggleAsync(), _ => !IsBusy);
            OpenSettingsCommand = new RelayCommand(_ => IsSettingsOpen = true, _ => !IsBusy);
            CloseSettingsCommand = new RelayCommand(async _ => await CloseSettingsAsync());
            ResetSettingsCommand = new RelayCommand(_ => ResetSettings());
            FindProfileCommand = new RelayCommand(async _ => await FindProfileAsync(), _ => !IsBusy);
            CheckUpdateCommand = new RelayCommand(async _ => await CheckForUpdateAsync(manual: true), _ => !IsUpdating);
            InstallUpdateCommand = new RelayCommand(async _ => await InstallUpdateAsync(hidden: false), _ => !IsUpdating && !IsBusy);
            ImportPresetsCommand = new RelayCommand(_ => ImportPresets());
            ExportPresetsCommand = new RelayCommand(_ => ExportPresets());
            OpenLogFolderCommand = new RelayCommand(_ => OpenLogFolder());

            _clock = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
                (_, _) => OnPropertyChanged(nameof(StatusDetail)), _dispatcher) { IsEnabled = false };
            _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background,
                (_, _) => HideToast(), _dispatcher) { IsEnabled = false };
            _updateTimer = new DispatcherTimer(UpdateInterval, DispatcherPriority.Background,
                async (_, _) => { if (Settings.CheckForUpdates) await CheckForUpdateAsync(manual: false); }, _dispatcher) { IsEnabled = false };
        }

        /// <summary>Runs once after launch, whether or not the window is shown.</summary>
        public async Task InitializeAsync(bool autostarted, bool forceActivate)
        {
            _ = Task.Run(UpdateService.CleanUp);

            if (Settings.LaunchOnStart) await ApplyAutostartAsync();
            if (Settings.ActivateOnStart || forceActivate) await StartAsync(userInitiated: true);

            _updateTimer.Start();
            if (!Settings.CheckForUpdates) return;
            await CheckForUpdateAsync(manual: false);

            // Right after sign-in nobody is mid-task yet, so finish the job quietly.
            if (autostarted && _stagedUpdate != null && UpdateService.CanInstall)
                await InstallUpdateAsync(hidden: true);
        }

        private static string L(string key) => LocalizationService.Instance[key];
        private static string L(string key, params object[] args) => string.Format(L(key), args);

        // ── Commands ──────────────────────────────────────────

        public ICommand ToggleCommand { get; }
        public ICommand OpenSettingsCommand { get; }
        public ICommand CloseSettingsCommand { get; }
        public ICommand ResetSettingsCommand { get; }
        public ICommand FindProfileCommand { get; }
        public ICommand CheckUpdateCommand { get; }
        public ICommand InstallUpdateCommand { get; }
        public ICommand ImportPresetsCommand { get; }
        public ICommand ExportPresetsCommand { get; }
        public ICommand OpenLogFolderCommand { get; }

        // ── State ─────────────────────────────────────────────

        public SettingsFile Settings => _settingsService.Data;
        public RoomViewModel Room { get; }
        public ObservableCollection<Preset> Presets { get; }
        public List<LanguageInfo> AvailableLanguages => LocalizationService.Instance.AvailableLanguages;
        public string VersionText => $"Goodbye Ahmet {UpdateService.CurrentVersion}";

        private bool _isRunning;
        public bool IsRunning
        {
            get => _isRunning;
            private set
            {
                if (!SetProperty(ref _isRunning, value)) return;
                _connectedAt = DateTime.UtcNow;
                _clock.IsEnabled = value;
                RefreshStatus();
                NotificationService.Instance.SetStatus($"Goodbye Ahmet: {L(value ? "Connected" : "Disconnected")}");
            }
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (!SetProperty(ref _isBusy, value)) return;
                RefreshStatus();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private string? _finderStatus;
        public string StatusTitle =>
            _finderStatus != null ? L("FinderTitle") :
            IsBusy && _wantRunning ? L("Connecting") :
            L(IsRunning ? "Connected" : "Disconnected");

        public string StatusDetail =>
            _finderStatus ?? (IsBusy ? "" :
            IsRunning ? L("ConnectedFor", FormatElapsed(DateTime.UtcNow - _connectedAt)) : L("PressToConnect"));

        private static string FormatElapsed(TimeSpan t) =>
            t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

        private void RefreshStatus()
        {
            OnPropertyChanged(nameof(StatusTitle));
            OnPropertyChanged(nameof(StatusDetail));
        }

        private bool _isSettingsOpen;
        public bool IsSettingsOpen
        {
            get => _isSettingsOpen;
            private set => SetProperty(ref _isSettingsOpen, value);
        }

        public string SelectedLanguage
        {
            get => Settings.Language;
            set
            {
                if (value == null || Settings.Language == value) return;
                Settings.Language = value;
                LocalizationService.Instance.CurrentLanguage = value;
                OnPropertyChanged();
                RefreshStatus();
                TrySave();
            }
        }

        private Preset? _selectedPreset;
        public Preset? SelectedPreset
        {
            get => _selectedPreset;
            set
            {
                if (!SetProperty(ref _selectedPreset, value) || value == null) return;
                Settings.UsePreset(value);
                // In the settings panel changes are applied together when it closes.
                if (!IsSettingsOpen) _ = CommitAsync();
            }
        }

        // ── Toast ─────────────────────────────────────────────

        private string _toast = "";
        public string Toast { get => _toast; private set => SetProperty(ref _toast, value); }

        private bool _isToastVisible;
        public bool IsToastVisible { get => _isToastVisible; private set => SetProperty(ref _isToastVisible, value); }

        public void ShowToast(string message)
        {
            Toast = message;
            IsToastVisible = true;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void HideToast()
        {
            _toastTimer.Stop();
            IsToastVisible = false;
        }

        // ── Connection ────────────────────────────────────────

        private async Task ToggleAsync()
        {
            if (IsRunning)
            {
                await StopAsync();
                Notify(L("Disconnected"), ToolTipIcon.Info);
            }
            else
            {
                await StartAsync(userInitiated: true);
            }
        }

        private async Task StartAsync(bool userInitiated)
        {
            if (IsBusy) return;
            _wantRunning = true;
            IsBusy = true;
            // Only a person resets the limit. If automatic restarts did, a broken
            // setup would restart forever.
            if (userInitiated) _restartAttempts = 0;

            try
            {
                var arguments = CurrentArguments();
                await Task.Run(() => _dpi.Start(arguments));
                _activeArguments = arguments;
                IsRunning = true;
                Notify(L("Connected"), ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                Logger.Error("Error starting GoodbyeDPI.", ex);
                _wantRunning = false;
                IsRunning = false;
                var message = App.IsAdmin ? L("StartFailed", ex.Message) : L("NotAdminWarning");
                ShowToast(message);
                Notify(message, ToolTipIcon.Error);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task StopAsync()
        {
            _wantRunning = false;
            IsBusy = true;
            try { await Task.Run(_dpi.Stop); }
            finally
            {
                IsRunning = false;
                IsBusy = false;
            }
        }

        private string CurrentArguments() =>
            GoodbyeDpiService.BuildArguments(Settings, GoodbyeDpiService.WriteTargetList(Settings));

        /// <summary>Tray balloons are only useful while the window is out of sight.</summary>
        private static void Notify(string message, ToolTipIcon icon)
        {
            if (System.Windows.Application.Current?.MainWindow?.IsVisible == true) return;
            NotificationService.Instance.ShowNotification("Goodbye Ahmet", message, icon);
        }

        private void OnUnexpectedExit(object? sender, GoodbyeDpiExitedEventArgs e) => _dispatcher.InvokeAsync(async () =>
        {
            if (_disposed || !_wantRunning) return;
            IsRunning = false;
            var message = L("GoodbyeDpiCrashed", e.ExitCode);
            ShowToast(message);
            Notify(message, ToolTipIcon.Warning);

            if (!Settings.AutoRestartOnCrash) return;
            var now = DateTime.UtcNow;
            if (now - _restartWindowStart > RestartWindow)
            {
                _restartWindowStart = now;
                _restartAttempts = 0;
            }
            if (_restartAttempts >= MaxRestartsPerWindow)
            {
                Logger.Warn("[Watchdog] Restart limit reached.");
                return;
            }

            _restartAttempts++;
            await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, _restartAttempts)));
            // The user may have connected, disconnected or quit in the meantime.
            if (_wantRunning && !IsRunning && !_disposed) await StartAsync(userInitiated: false);
        });

        // ── Profile finder ────────────────────────────────────

        private async Task FindProfileAsync()
        {
            if (IsSettingsOpen && !await CloseSettingsAsync()) return;
            if (IsBusy) return;

            var wasRunning = IsRunning;
            if (wasRunning) await StopAsync();
            IsBusy = true;
            Preset? best = null;
            string message;
            try
            {
                var candidates = PresetService.GetPresets();
                var progress = new Progress<(int Index, Preset Preset)>(p =>
                {
                    if (!IsBusy) return;
                    _finderStatus = $"{p.Preset.Name} ({p.Index + 1}/{candidates.Count})";
                    RefreshStatus();
                });
                (best, var score) = await ProfileFinder.FindAsync(_dpi, candidates, progress);
                message = L("FinderDone", best?.Name ?? "", score, ProfileFinder.MaxScore);
            }
            catch (Exception ex)
            {
                Logger.Error("[Finder] Failed.", ex);
                best = null;
                message = App.IsAdmin ? L("StartFailed", ex.Message) : L("NotAdminWarning");
            }
            _finderStatus = null;
            IsBusy = false;

            if (best != null)
            {
                Settings.UsePreset(best);
                SyncSelectedPreset();
                TrySave();
            }
            if (best != null || wasRunning) await StartAsync(userInitiated: true);
            ShowToast(message);
        }

        // ── Settings ──────────────────────────────────────────

        private async Task<bool> CloseSettingsAsync()
        {
            var error = ValidateSettings();
            if (error != null)
            {
                ShowToast(error);
                return false;
            }
            HideToast();
            IsSettingsOpen = false;
            SyncSelectedPreset();
            await CommitAsync();
            return true;
        }

        /// <summary>Saves, then brings Windows and the running bypass in line with the settings.</summary>
        private async Task CommitAsync()
        {
            TrySave();
            if (Settings.LaunchOnStart != _autostartApplied) await ApplyAutostartAsync();
            if (IsRunning && !IsBusy && CurrentArguments() != _activeArguments) await StartAsync(userInitiated: true);
        }

        private async Task ApplyAutostartAsync()
        {
            var enabled = Settings.LaunchOnStart;
            try
            {
                await Task.Run(() => AutostartService.Apply(enabled));
                _autostartApplied = enabled;
            }
            catch (Exception ex)
            {
                Logger.Error("[Autostart] Could not update the scheduled task.", ex);
                ShowToast(L("AutostartFailed"));
            }
        }

        private void SyncSelectedPreset()
        {
            _selectedPreset = Presets.FirstOrDefault(Settings.Matches);
            OnPropertyChanged(nameof(SelectedPreset));
        }

        private bool TrySave()
        {
            try
            {
                _settingsService.Save();
                return true;
            }
            catch (Exception ex)
            {
                ShowToast(L("ErrorSavingSettings", ex.Message));
                return false;
            }
        }

        private string? ValidateSettings()
        {
            static bool Bad(string value, Func<string?, bool> check) => !string.IsNullOrWhiteSpace(value) && !check(value);

            if (Bad(Settings.Modeset, InputValidator.IsModeset)) return L("ValidationModeset");
            if (Bad(Settings.TTL, InputValidator.IsTtl)) return L("ValidationTtl");
            if (!InputValidator.TryNormalizeExtraArgs(Settings.ExtraArgs, out _)) return L("ValidationExtraArgs");
            if (Bad(Settings.V4Address, InputValidator.IsIp)) return L("ValidationIpV4");
            if (Bad(Settings.V6Address, InputValidator.IsIp)) return L("ValidationIpV6");
            if (Bad(Settings.V4Port, InputValidator.IsPort)) return L("ValidationPortV4");
            if (Bad(Settings.V6Port, InputValidator.IsPort)) return L("ValidationPortV6");
            if (Settings.TargetedMode && InputValidator.ParseHosts(Settings.TargetSites).Count == 0) return L("ValidationTargets");
            return null;
        }

        private void ResetSettings()
        {
            _settingsService.ResetToDefaults();
            OnPropertyChanged(nameof(Settings));
            SyncSelectedPreset();
            ShowToast(L("SettingsReset"));
        }

        private void OpenLogFolder() =>
            Process.Start(new ProcessStartInfo(Logger.LogDirectory) { UseShellExecute = true });

        // ── Presets ───────────────────────────────────────────

        private static Preset Starred(Preset p)
        {
            var copy = new SettingsFile();
            copy.UsePreset(p);
            return Snapshot(copy, $"★ {p.Name}");
        }

        private static Preset Snapshot(SettingsFile s, string name) => new()
        {
            Name = name,
            Modeset = s.Modeset,
            TTL = s.TTL,
            ExtraArgs = s.ExtraArgs,
            DNSV4Address = s.V4Address,
            DNSV4Port = s.V4Port,
            DNSV6Address = s.V6Address,
            DNSV6Port = s.V6Port,
        };

        private void ImportPresets()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var imported = PresetImportExportService.ImportFromFile(dialog.FileName);
                var stored = PresetImportExportService.LoadCustom();
                stored.AddRange(imported);
                PresetImportExportService.SaveCustom(stored);
                foreach (var p in imported) Presets.Add(Starred(p));
                ShowToast(L("PresetsImported", imported.Count));
            }
            catch (Exception ex)
            {
                Logger.Error("Preset import failed.", ex);
                ShowToast(L("ImportFailed", ex.Message));
            }
        }

        private void ExportPresets()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "goodbye-ahmet-presets.json" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var presets = PresetImportExportService.LoadCustom();
                presets.Add(Snapshot(Settings, "Exported Configuration"));
                PresetImportExportService.ExportToFile(dialog.FileName, presets);
                ShowToast(L("PresetsExported"));
            }
            catch (Exception ex)
            {
                Logger.Error("Preset export failed.", ex);
                ShowToast(L("ExportFailed", ex.Message));
            }
        }

        // ── Updates ───────────────────────────────────────────

        private bool _isUpdateAvailable;
        public bool IsUpdateAvailable { get => _isUpdateAvailable; private set => SetProperty(ref _isUpdateAvailable, value); }

        private string _updateText = "";
        public string UpdateText { get => _updateText; private set => SetProperty(ref _updateText, value); }

        private double _updateProgress;
        public double UpdateProgress { get => _updateProgress; private set => SetProperty(ref _updateProgress, value); }

        private bool _isUpdating;
        public bool IsUpdating
        {
            get => _isUpdating;
            private set
            {
                if (SetProperty(ref _isUpdating, value)) CommandManager.InvalidateRequerySuggested();
            }
        }

        private async Task CheckForUpdateAsync(bool manual)
        {
            if (IsUpdating) return;
            IsUpdating = true;
            try
            {
                var found = await UpdateService.CheckAsync();
                if (found == null)
                {
                    if (manual) ShowToast(L("UpToDate"));
                    return;
                }
                if (found.Version != _update?.Version) _stagedUpdate = null;
                _update = found;
                UpdateText = L("UpdateAvailable", found.Version);
                IsUpdateAvailable = true;

                if (Settings.CheckForUpdates && _stagedUpdate == null) await DownloadUpdateAsync(found);
            }
            catch (Exception ex)
            {
                Logger.Warn("[Update] Check or download failed.", ex);
                if (manual) ShowToast(L("UpdateFailed", ex.Message));
            }
            finally
            {
                IsUpdating = false;
            }
        }

        private async Task DownloadUpdateAsync(UpdateService.UpdateInfo update)
        {
            try
            {
                UpdateText = L("UpdateDownloading", update.Version);
                _stagedUpdate = await UpdateService.DownloadAsync(update, new Progress<double>(p => UpdateProgress = p));
                UpdateText = L("UpdateReady", update.Version);
            }
            catch
            {
                UpdateText = L("UpdateAvailable", update.Version);
                throw;
            }
            finally
            {
                UpdateProgress = 0;
            }
        }

        private async Task InstallUpdateAsync(bool hidden)
        {
            if (_update == null || IsUpdating) return;
            if (!UpdateService.CanInstall)
            {
                ShowToast(L("UpdateNeedsExe"));
                return;
            }

            IsUpdating = true;
            var wasRunning = IsRunning;
            try
            {
                if (_stagedUpdate == null) await DownloadUpdateAsync(_update);
                if (IsRunning) await StopAsync();
                await Room.LeaveAsync();
                var staged = _stagedUpdate!;
                await Task.Run(() => UpdateService.ReplaceFiles(staged, AppPaths.AppBaseDirectory));
                UpdateService.Relaunch(hidden, wasRunning);
                System.Windows.Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                Logger.Error("[Update] Installation failed.", ex);
                _stagedUpdate = null;
                ShowToast(L("UpdateFailed", ex.Message));
                if (wasRunning && !IsRunning) await StartAsync(userInitiated: true);
            }
            finally
            {
                IsUpdating = false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _clock.Stop();
            _toastTimer.Stop();
            _updateTimer.Stop();
            _dpi.UnexpectedExit -= OnUnexpectedExit;
            _dpi.Dispose();
            Room.Dispose();
        }
    }
}
