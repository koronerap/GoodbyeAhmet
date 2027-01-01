using GoodbyeAhmet.Mobile.Services;
using GoodbyeAhmet.Mobile.ViewModels;

namespace GoodbyeAhmet.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddSingleton<SettingsService>();
        builder.Services.AddSingleton<DnsBlocklistService>();
        builder.Services.AddSingleton<RoomViewModel>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainPage>();

        // The boxes around these fields already mark them; drop Android's underline.
        var none = global::Android.Content.Res.ColorStateList.ValueOf(global::Android.Graphics.Color.Transparent);
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("NoUnderline", (h, _) => h.PlatformView.BackgroundTintList = none);
        Microsoft.Maui.Handlers.EditorHandler.Mapper.AppendToMapping("NoUnderline", (h, _) => h.PlatformView.BackgroundTintList = none);
        Microsoft.Maui.Handlers.PickerHandler.Mapper.AppendToMapping("NoUnderline", (h, _) => h.PlatformView.BackgroundTintList = none);

        var app = builder.Build();

        // Here rather than with the window: the VPN's notification needs the
        // texts too, and it may appear before any window does.
        LocalizationService.Instance.Load(app.Services.GetRequiredService<SettingsService>().Language);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Crash: {e.ExceptionObject}");
        return app;
    }
}
