using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using GoodbyeAhmetWPF.Services;
using GoodbyeAhmetWPF.ViewModels;

namespace GoodbyeAhmetWPF;

public partial class App : System.Windows.Application
{
    private Mutex? _mutex;
    private bool _mutexOwned;
    private EventWaitHandle? _showSignal;
    private MainViewModel? _viewModel;

    public static bool IsAdmin { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        InstallExceptionHandlers();

        if (e.Args.Contains(InstallerService.RemoveArgument))
        {
            InstallerService.Remove(settings: e.Args.Contains(InstallerService.RemoveSettingsArgument));
            Environment.Exit(0);
        }

        var autostarted = e.Args.Contains(AutostartService.Argument);
        var updated = e.Args.Contains(UpdateService.UpdatedArgument);

        if (!ClaimSingleInstance(waitForPrevious: updated))
        {
            // Bring the copy that is already running to the front instead.
            if (!autostarted) _showSignal?.Set();
            Shutdown();
            return;
        }

        using (var identity = WindowsIdentity.GetCurrent())
            IsAdmin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        Logger.Info($"Application starting. Version={UpdateService.CurrentVersion}, Admin={IsAdmin}, Args={string.Join(' ', e.Args)}");

        _ = Task.Run(InstallerService.UpdateListedVersion);

        var viewModel = _viewModel = new MainViewModel();
        var window = new MainWindow(viewModel);
        MainWindow = window;

        ThreadPool.RegisterWaitForSingleObject(_showSignal!,
            (_, _) => Dispatcher.InvokeAsync(window.ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);

        if (autostarted) NotificationService.Instance.EnsureVisible();
        else window.Show();

        _ = viewModel.InitializeAsync(autostarted, forceActivate: e.Args.Contains(UpdateService.ActivateArgument));
    }

    private bool ClaimSingleInstance(bool waitForPrevious)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? "anon";
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\GoodbyeAhmetWPF_Show{AppPaths.InstanceSuffix}_{sid}");
        _mutex = new Mutex(false, $@"Local\GoodbyeAhmetWPF{AppPaths.InstanceSuffix}_{sid}");
        try { _mutexOwned = _mutex.WaitOne(waitForPrevious ? TimeSpan.FromSeconds(20) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { _mutexOwned = true; }
        return _mutexOwned;
    }

    private void InstallExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Logger.Error("AppDomain unhandled exception.", args.ExceptionObject as Exception);

        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error("Dispatcher unhandled exception.", args.Exception);
            args.Handled = true;
            if (MainWindow != null && _viewModel != null)
            {
                _viewModel.ShowToast(args.Exception.Message);
                return;
            }
            // Nothing is on screen yet, so staying alive would leave an invisible process.
            System.Windows.MessageBox.Show($"{args.Exception.Message}\n\n{Logger.LogDirectory}", "Goodbye Ahmet",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // MainWindow is already null here once the window has closed, so the view
        // model is held separately; it owns the GoodbyeDPI process.
        if (_viewModel != null)
        {
            _viewModel.Dispose();
            NotificationService.Instance.Dispose();
        }
        Logger.Info($"Application exiting with code {e.ApplicationExitCode}.");
        if (_mutexOwned) _mutex!.ReleaseMutex();
        _mutex?.Dispose();
        _showSignal?.Dispose();
        base.OnExit(e);
    }
}
