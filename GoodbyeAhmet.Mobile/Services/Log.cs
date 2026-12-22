namespace GoodbyeAhmet.Mobile.Services;

/// <summary>A small log file the user can share. It never holds the names of visited sites.</summary>
public static class Log
{
    private const long MaxBytes = 256 * 1024;
    private static readonly object Gate = new();

    public static string FilePath { get; } = Path.Combine(FileSystem.CacheDirectory, "goodbyeahmet.log");

    public static void Write(string message)
    {
#if ANDROID
        global::Android.Util.Log.Info("GoodbyeAhmet", message);
#endif
        lock (Gate)
        {
            try
            {
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes) File.WriteAllLines(FilePath, File.ReadLines(FilePath).TakeLast(500).ToArray());
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}\n");
            }
            catch (IOException) { } // a full disk must not stop the VPN
        }
    }
}
