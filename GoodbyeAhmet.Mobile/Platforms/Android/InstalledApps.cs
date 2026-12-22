using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using CommunityToolkit.Mvvm.ComponentModel;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

public sealed partial class AppItem(string package, string name, ImageSource? icon, Action<AppItem> toggled) : ObservableObject
{
    public string Package => package;
    public string Name => name;
    public ImageSource? Icon => icon;

    [ObservableProperty] private bool _isExcluded;
    partial void OnIsExcludedChanged(bool value) => toggled(this);

    internal static AppItem Create(string package, string name, ImageSource? icon, bool excluded, Action<AppItem> toggled)
    {
#pragma warning disable MVVMTK0034 // set the field, so that loading does not count as a change
        return new AppItem(package, name, icon, toggled) { _isExcluded = excluded };
#pragma warning restore MVVMTK0034
    }
}

public static class InstalledApps
{
    /// <summary>Apps with a launcher icon, the chosen ones first.</summary>
    public static List<AppItem> Load(IReadOnlySet<string> excluded, Action<AppItem> toggled)
    {
        var context = Platform.AppContext;
        var packages = context.PackageManager!;
        var launchable = new Intent(Intent.ActionMain).AddCategory(Intent.CategoryLauncher);
        return [.. packages.QueryIntentActivities(launchable, 0)
            .Select(r => r.ActivityInfo?.ApplicationInfo)
            .Where(a => a?.PackageName != null && a.PackageName != context.PackageName)
            .DistinctBy(a => a!.PackageName)
            .Select(a => AppItem.Create(a!.PackageName!, a.LoadLabel(packages)?.ToString() ?? a.PackageName!, Icon(a, packages), excluded.Contains(a.PackageName!), toggled))
            .OrderByDescending(a => a.IsExcluded).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static ImageSource? Icon(ApplicationInfo app, PackageManager packages)
    {
        const int size = 96;
        try
        {
            using var drawable = app.LoadIcon(packages);
            if (drawable == null) return null;
            using var bitmap = Bitmap.CreateBitmap(size, size, Bitmap.Config.Argb8888!)!;
            using var canvas = new Canvas(bitmap);
            drawable.SetBounds(0, 0, size, size);
            drawable.Draw(canvas);
            using var stream = new MemoryStream();
            bitmap.Compress(Bitmap.CompressFormat.Png!, 100, stream);
            var bytes = stream.ToArray();
            return ImageSource.FromStream(() => new MemoryStream(bytes));
        }
        catch (Java.Lang.Exception) { return null; }
    }
}
