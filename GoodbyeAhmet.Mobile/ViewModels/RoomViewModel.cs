using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GoodbyeAhmet.Mobile.Platforms.Android;
using GoodbyeAhmet.Mobile.Services;
using GoodbyeAhmet.Rooms;

namespace GoodbyeAhmet.Mobile.ViewModels;

/// <summary>The room panel.</summary>
public sealed partial class RoomViewModel : ObservableObject
{
    private static LocalizationService Loc => LocalizationService.Instance;

    private readonly SettingsService _settings;
    private RoomStatus _status = RoomStatus.Off;

    /// <summary>A short message for the user.</summary>
    public event Action<string>? Notified;

    public RoomViewModel(SettingsService settings)
    {
        _settings = settings;
        var dispatcher = Application.Current!.Dispatcher;
        Platforms.Android.Room.Changed += status => dispatcher.Dispatch(() => Apply(status));
        Loc.PropertyChanged += (_, _) => Apply(_status);
        Apply(Platforms.Android.Room.Status);
    }

    /// <summary>Everybody in the room, this phone first.</summary>
    public ObservableCollection<RoomMemberRow> Members { get; } = [];

    public string MemberName { get => _settings.RoomMemberName; set { _settings.RoomMemberName = value ?? ""; OnPropertyChanged(); } }
    public string CodeText { get => _settings.RoomCode; set { _settings.RoomCode = value ?? ""; OnPropertyChanged(); } }

    public bool IsInRoom => _status.Phase is RoomPhase.Connecting or RoomPhase.Connected or RoomPhase.Unreachable;
    public bool IsOutside => !IsInRoom;
    public bool IsAlone => IsInRoom && _status.Members.Count == 0;
    public string Code => _status.Code?.ToString() ?? "";
    public string StatusText => _status.Phase switch
    {
        RoomPhase.Connecting => Loc["Connecting"],
        RoomPhase.Connected => Loc["RoomConnected"],
        RoomPhase.Unreachable => Loc["RoomUnreachable"],
        _ => "",
    };

    [RelayCommand]
    private Task CreateAsync() => EnterAsync(RoomCode.Create());

    [RelayCommand]
    private Task JoinAsync()
    {
        if (RoomCode.TryParse(CodeText, out var code)) return EnterAsync(code);
        Notified?.Invoke(Loc["RoomCodeInvalid"]);
        return Task.CompletedTask;
    }

    private async Task EnterAsync(RoomCode code)
    {
        if (string.IsNullOrWhiteSpace(MemberName)) { Notified?.Invoke(Loc["RoomNameMissing"]); return; }
        if (!await Vpn.RequestPermissionAsync()) { Notified?.Invoke(Loc["VpnDenied"]); return; }
        CodeText = code.ToString();
        Platforms.Android.Room.Join(Platform.AppContext, code, MemberName);
    }

    [RelayCommand]
    private void Leave() => Platforms.Android.Room.Leave(Platform.AppContext);

    [RelayCommand]
    private async Task CopyAsync(string text)
    {
        await Clipboard.Default.SetTextAsync(text);
        // Newer Android versions show that something was copied themselves.
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Notified?.Invoke(Loc["Copied"]);
    }

    private void Apply(RoomStatus status)
    {
        if (status.Phase == RoomPhase.Failed && _status.Phase != RoomPhase.Failed) Notified?.Invoke(Loc.Get("RoomFailed", status.Error ?? ""));
        _status = status;

        var wanted = new List<RoomMemberRow>();
        if (IsInRoom && status.Address != null) wanted.Add(new RoomMemberRow(Loc.Get("RoomYou", MemberName.Trim()), status.Address));
        if (IsInRoom)
            wanted.AddRange(status.Members.Select(m => new RoomMemberRow(m.Name, m.Address)
            {
                Direct = m.Direct,
                Latency = m.LatencyMs is { } ms ? Loc.Get("RoomLatency", Math.Round(ms)) : "",
            }));
        RoomMemberRow.Update(Members, wanted);

        OnPropertyChanged(nameof(IsInRoom));
        OnPropertyChanged(nameof(IsOutside));
        OnPropertyChanged(nameof(IsAlone));
        OnPropertyChanged(nameof(Code));
        OnPropertyChanged(nameof(StatusText));
    }
}
