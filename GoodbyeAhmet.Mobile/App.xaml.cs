namespace GoodbyeAhmet.Mobile;

public partial class App : Application
{
    public App() => InitializeComponent();

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(IPlatformApplication.Current!.Services.GetRequiredService<MainPage>());
}
