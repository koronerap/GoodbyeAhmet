using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GoodbyeAhmetWPF.Services;
using GoodbyeAhmetWPF.ViewModels;

namespace GoodbyeAhmetWPF;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow(MainViewModel viewModel)
    {
        _vm = viewModel;
        DataContext = viewModel;
        InitializeComponent();

        var tray = NotificationService.Instance;
        tray.SetDoubleClickAction(ShowFromTray);
        tray.SetMenu(
            ("Show", ShowFromTray),
            ("ToggleConnection", () => _vm.ToggleCommand.Execute(null)),
            ("Exit", Close));

        _vm.PropertyChanged += OnViewModelChanged;
        _vm.Room.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RoomViewModel.IsOpen)) AnimatePanel(RoomPanel, RoomShift, () => _vm.Room.IsOpen);
        };
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsRunning):
                AnimateConnection(_vm.IsRunning);
                break;
            case nameof(MainViewModel.IsSettingsOpen):
                if (_vm.IsSettingsOpen) SettingsScroll.ScrollToTop();
                AnimatePanel(SettingsPanel, SettingsShift, () => _vm.IsSettingsOpen);
                break;
        }
    }

    // ── Motion ────────────────────────────────────────────

    private static bool MotionEnabled => SystemParameters.ClientAreaAnimation;

    private static void Animate(IAnimatable target, DependencyProperty property, double to, double seconds, IEasingFunction? ease = null, double? from = null)
        => target.BeginAnimation(property, new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromSeconds(MotionEnabled ? seconds : 0),
            EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut },
        });

    /// <summary>The connected colour floods the window from the switch, or drains back into it.</summary>
    private void AnimateConnection(bool on)
    {
        var ease = new CubicEase { EasingMode = on ? EasingMode.EaseOut : EasingMode.EaseInOut };
        Animate(FloodScale, ScaleTransform.ScaleXProperty, on ? 1 : 0, on ? 0.85 : 0.5, ease);
        Animate(FloodScale, ScaleTransform.ScaleYProperty, on ? 1 : 0, on ? 0.85 : 0.5, ease);

        if (on && MotionEnabled)
        {
            Animate(PulseScale, ScaleTransform.ScaleXProperty, 2.3, 0.9, from: 1);
            Animate(PulseScale, ScaleTransform.ScaleYProperty, 2.3, 0.9, from: 1);
            Animate(Pulse, OpacityProperty, 0, 0.9, from: 0.7);
        }

        Animate(StatusShift, TranslateTransform.YProperty, 0, 0.45, new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut }, from: MotionEnabled ? 16 : 0);
        Animate(StatusText, OpacityProperty, 1, 0.35, from: 0);
    }

    /// <summary>Slides a panel over the home view, or away from it.</summary>
    private void AnimatePanel(FrameworkElement panel, TranslateTransform shift, Func<bool> isOpen)
    {
        var open = isOpen();
        if (open) panel.Visibility = Visibility.Visible;

        var width = ActualWidth;
        var slide = new DoubleAnimation(open ? 0 : width, TimeSpan.FromSeconds(MotionEnabled ? 0.34 : 0))
        {
            From = open ? width : null,
            EasingFunction = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn },
        };
        if (!open)
        {
            slide.Completed += (_, _) =>
            {
                if (!isOpen()) panel.Visibility = Visibility.Collapsed;
            };
        }
        shift.BeginAnimation(TranslateTransform.XProperty, slide);
        // The home view drifts the other way, which reads as depth.
        Animate(HomeShift, TranslateTransform.XProperty, open ? -70 : 0, 0.34);
        HomeView.IsEnabled = !open;
    }

    // ── Window chrome ─────────────────────────────────────

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        const int cornerPreference = 33;
        var round = 2;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, cornerPreference, ref round, sizeof(int));
        // Matches the state reached while the window was still hidden in the tray.
        if (_vm.IsRunning) AnimateConnection(true);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_vm.IsSettingsOpen || _vm.Room.IsOpen))
        {
            (_vm.IsSettingsOpen ? _vm.CloseSettingsCommand : _vm.Room.CloseCommand).Execute(null);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        if (WindowState == WindowState.Minimized) Hide();
        base.OnStateChanged(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        System.Windows.Application.Current.Shutdown();
    }

    // ── Numeric fields ────────────────────────────────────

    private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        => e.Handled = !InputValidator.IsDigitsOnly(e.Text);

    private void NumericOnly_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(typeof(string)) is not string text || !InputValidator.IsDigitsOnly(text))
            e.CancelCommand();
    }
}
