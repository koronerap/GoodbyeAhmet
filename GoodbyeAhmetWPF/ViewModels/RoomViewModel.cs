using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using GoodbyeAhmet.Rooms;
using GoodbyeAhmetWPF.Models;
using GoodbyeAhmetWPF.Services;

namespace GoodbyeAhmetWPF.ViewModels
{
    /// <summary>The room panel. The name and last code live in the user's settings.</summary>
    public sealed class RoomViewModel : ViewModelBase, IDisposable
    {
        private readonly RoomService _rooms;
        private readonly Func<SettingsFile> _settings;
        private readonly Action _save;
        private readonly Action<string> _toast;
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private RoomStatus _status = RoomStatus.Off;

        public RoomViewModel(RoomService rooms, Func<SettingsFile> settings, Action save, Action<string> toast)
        {
            _rooms = rooms;
            _settings = settings;
            _save = save;
            _toast = toast;

            _rooms.StatusChanged += (_, status) => _dispatcher.BeginInvoke(() => Apply(status));
            LocalizationService.Instance.PropertyChanged += OnLanguageChanged;

            OpenCommand = new RelayCommand(_ => IsOpen = true);
            CloseCommand = new RelayCommand(_ => Close());
            CreateCommand = new RelayCommand(async _ => await EnterAsync(RoomCode.Create()), _ => !IsBusy && !IsInRoom);
            JoinCommand = new RelayCommand(async _ => await JoinAsync(), _ => !IsBusy && !IsInRoom);
            LeaveCommand = new RelayCommand(async _ => await LeaveAsync(), _ => !IsBusy);
            CopyCommand = new RelayCommand(text => Copy((string)text!));
        }

        public ICommand OpenCommand { get; }
        public ICommand CloseCommand { get; }
        public ICommand CreateCommand { get; }
        public ICommand JoinCommand { get; }
        public ICommand LeaveCommand { get; }
        public ICommand CopyCommand { get; }

        /// <summary>Everybody in the room, this computer first.</summary>
        public ObservableCollection<RoomMemberRow> Members { get; } = [];

        public bool IsInRoom => _status.Phase is RoomPhase.Connecting or RoomPhase.Connected or RoomPhase.Unreachable;
        public bool IsAlone => IsInRoom && _status.Members.Count == 0;
        public string Code => _status.Code?.ToString() ?? "";
        public string StatusText => _status.Phase switch
        {
            RoomPhase.Connecting => L("Connecting"),
            RoomPhase.Connected => L("RoomConnected"),
            RoomPhase.Unreachable => L("RoomUnreachable"),
            _ => "",
        };

        private bool _isOpen;
        public bool IsOpen { get => _isOpen; private set => SetProperty(ref _isOpen, value); }

        private bool _isBusy;
        private bool IsBusy
        {
            get => _isBusy;
            set
            {
                _isBusy = value;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private static string L(string key) => LocalizationService.Instance[key];

        private void Close()
        {
            IsOpen = false;
            _save();
        }

        private async Task JoinAsync()
        {
            if (RoomCode.TryParse(_settings().RoomCode, out var code)) await EnterAsync(code);
            else _toast(L("RoomCodeInvalid"));
        }

        private async Task EnterAsync(RoomCode code)
        {
            var name = _settings().RoomMemberName;
            if (string.IsNullOrWhiteSpace(name))
            {
                _toast(L("RoomNameMissing"));
                return;
            }

            _settings().RoomCode = code.ToString();
            _save();
            IsBusy = true;
            try { await Task.Run(() => _rooms.Join(code, name)); }
            catch (Exception ex) { Logger.Error("[Room] Could not join.", ex); } // shown by Apply
            finally { IsBusy = false; }
        }

        public async Task LeaveAsync()
        {
            IsBusy = true;
            try { await Task.Run(_rooms.Leave); }
            finally { IsBusy = false; }
        }

        private void Copy(string text)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                _toast(L("Copied"));
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                // Another program is holding the clipboard.
                Logger.Warn("[Room] Copy failed.", ex);
            }
        }

        private void Apply(RoomStatus status)
        {
            var phaseChanged = status.Phase != _status.Phase;
            _status = status;
            UpdateRows();
            Refresh();
            if (!phaseChanged) return;

            if (status.Phase == RoomPhase.Failed) _toast(string.Format(L("RoomFailed"), status.Error));
            CommandManager.InvalidateRequerySuggested();
        }

        private void UpdateRows()
        {
            var wanted = new List<RoomMemberRow>();
            if (IsInRoom && _status.Address != null)
                wanted.Add(new(string.Format(L("RoomYou"), _settings().RoomMemberName.Trim()), _status.Address));
            if (IsInRoom)
                wanted.AddRange(_status.Members.Select(m => new RoomMemberRow(m.Name, m.Address)
                {
                    Direct = m.Direct,
                    Latency = m.LatencyMs is { } ms ? string.Format(L("RoomLatency"), Math.Round(ms)) : "",
                }));
            RoomMemberRow.Update(Members, wanted);
        }

        private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            UpdateRows();
            Refresh();
        }

        private void Refresh()
        {
            OnPropertyChanged(nameof(IsInRoom));
            OnPropertyChanged(nameof(IsAlone));
            OnPropertyChanged(nameof(Code));
            OnPropertyChanged(nameof(StatusText));
        }

        public void Dispose()
        {
            LocalizationService.Instance.PropertyChanged -= OnLanguageChanged;
            _rooms.Dispose();
        }
    }
}
