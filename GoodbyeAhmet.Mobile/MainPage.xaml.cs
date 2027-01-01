using GoodbyeAhmet.Mobile.ViewModels;

namespace GoodbyeAhmet.Mobile;

public partial class MainPage : ContentPage
{
    private static readonly Color FaceOff = Color.FromArgb("#2C3A6E"), Blue = Color.FromArgb("#1769F0");

    private readonly MainViewModel _vm;
    private bool _shownConnected, _shownBusy, _appeared;
    private string _shownTitle = "";

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = _vm = viewModel;
        CodeEntry.Keyboard = Keyboard.Create(KeyboardFlags.CapitalizeCharacter);
        _vm.PropertyChanged += (_, _) => ShowState();
        _vm.Notified += Notify;
        // The backdrop is centred on the switch wherever the layout puts it.
        Switch.SizeChanged += (_, _) => PlaceField();
        HomeView.SizeChanged += (_, _) => Dispatcher.Dispatch(PlaceField);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ShowState();
        Window.Stopped += (_, _) => Field.IsPaused = true;
        Window.Resumed += (_, _) => Field.IsPaused = SettingsPanel.IsVisible || RoomPanel.IsVisible;
        if (_appeared) return;
        _appeared = true;
        await _vm.OnFirstAppearedAsync();
    }

    private void PlaceField()
    {
        double y = Switch.Height / 2;
        for (VisualElement? e = Switch; e != null && e != HomeView; e = e.Parent as VisualElement) y += e.Y;
        Field.CentreY = y;
    }

    private void ShowState()
    {
        if (_vm.IsBusy != _shownBusy) Spinner.SetRunning(_shownBusy = _vm.IsBusy);
        if (_vm.StatusTitle != _shownTitle)
        {
            _shownTitle = _vm.StatusTitle;
            (StatusText.Opacity, StatusText.TranslationY) = (0, 12);
            _ = StatusText.FadeToAsync(1, 260);
            _ = StatusText.TranslateToAsync(0, 0, 320, Easing.CubicOut);
        }
        if (_vm.IsConnected == _shownConnected) return;
        _shownConnected = _vm.IsConnected;
        var (from, to) = _shownConnected ? (0.0, 1.0) : (1.0, 0.0);
        new Animation(v =>
        {
            Face.Fill = new SolidColorBrush(Mix(FaceOff, Colors.White, v));
            Icon.Stroke = new SolidColorBrush(Mix(Colors.White, Blue, v));
        }, from, to).Commit(this, "Switch", 16, 350, Easing.CubicOut);
        if (_shownConnected)
        {
            (Pulse.Opacity, Pulse.Scale) = (0.9, 1);
            _ = Pulse.FadeToAsync(0, 700);
            _ = Pulse.ScaleToAsync(1.7, 700, Easing.CubicOut);
        }
    }

    private static Color Mix(Color a, Color b, double t) =>
        new((float)(a.Red + (b.Red - a.Red) * t), (float)(a.Green + (b.Green - a.Green) * t), (float)(a.Blue + (b.Blue - a.Blue) * t));

    private void OnSwitchPressed(object? sender, EventArgs e)
    {
        // Unlike MAUI's HapticFeedback, this needs no vibration permission.
        (SwitchButton.Handler?.PlatformView as global::Android.Views.View)?.PerformHapticFeedback(global::Android.Views.FeedbackConstants.VirtualKey);
        _ = Switch.ScaleToAsync(0.93, 80);
    }

    private void OnSwitchReleased(object? sender, EventArgs e) => _ = Switch.ScaleToAsync(1, 260, Easing.CubicOut);

    private static void Notify(string message) =>
        global::Android.Widget.Toast.MakeText(Platform.AppContext, message, global::Android.Widget.ToastLength.Long)?.Show();

    /// <summary>Lets the whole row work as its switch.</summary>
    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Grid row && row.Children.OfType<Microsoft.Maui.Controls.Switch>().FirstOrDefault() is { } toggle) toggle.IsToggled = !toggle.IsToggled;
    }

    // ---- Panels -------------------------------------------------------------

    private async void OnOpenSettings(object? sender, EventArgs e)
    {
        await OpenAsync(SettingsPanel, HomeView);
        Field.IsPaused = true;
    }

    private async void OnOpenRoom(object? sender, EventArgs e)
    {
        await OpenAsync(RoomPanel, HomeView);
        Field.IsPaused = true;
    }

    private async void OnOpenApps(object? sender, EventArgs e)
    {
        AppsLoading.IsRunning = _vm.Apps == null;
        await OpenAsync(AppsPanel, SettingsPanel);
        await _vm.LoadAppsAsync();
        AppsLoading.IsRunning = false;
    }

    private void OnClosePanel(object? sender, EventArgs e) => ClosePanel();

    protected override bool OnBackButtonPressed() => ClosePanel() || base.OnBackButtonPressed();

    private bool ClosePanel()
    {
        if (AppsPanel.IsVisible) _ = CloseAsync(AppsPanel, SettingsPanel);
        else if (SettingsPanel.IsVisible)
        {
            Field.IsPaused = false;
            _ = CloseAsync(SettingsPanel, HomeView);
        }
        else if (RoomPanel.IsVisible)
        {
            Field.IsPaused = false;
            _ = CloseAsync(RoomPanel, HomeView);
        }
        else return false;
        return true;
    }

    private Task OpenAsync(View panel, View behind)
    {
        panel.TranslationX = Width;
        panel.IsVisible = true;
        return Task.WhenAll(panel.TranslateToAsync(0, 0, 320, Easing.CubicOut), behind.TranslateToAsync(-Width / 4, 0, 320, Easing.CubicOut));
    }

    private async Task CloseAsync(View panel, View behind)
    {
        await Task.WhenAll(panel.TranslateToAsync(Width, 0, 260, Easing.CubicIn), behind.TranslateToAsync(0, 0, 260, Easing.CubicOut));
        panel.IsVisible = false;
    }
}
