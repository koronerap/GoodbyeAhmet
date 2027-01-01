using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>The app's side of installer/setup.iss.</summary>
    public static class InstallerService
    {
        /// <summary>Cleans up outside the app folder and exits. The uninstaller runs the app with this.</summary>
        public const string RemoveArgument = "--remove";
        public const string RemoveSettingsArgument = "--remove-settings";

        private const string DriverKey = @"SYSTEM\CurrentControlSet\Services\WinDivert";

        private static string Id => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .First(a => a.Key == "InstallerId").Value!;

        /// <summary>
        /// Keeps the version in the Windows list of installed apps right after an update from
        /// inside the app. Does nothing for a copy that came from the zip package.
        /// </summary>
        public static void UpdateListedVersion()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{Id}_is1", writable: true);
                if (key?.GetValue("InstallLocation") is not string folder || !IsThisFolder(folder)) return;
                var version = UpdateService.CurrentVersion.ToString();
                if (key.GetValue("DisplayVersion") as string == version) return;
                key.SetValue("DisplayVersion", version);
                if (key.GetValue("DisplayName") is string name) Logger.Info($"[Installer] {name} is listed as {version}.");
            }
            catch (Exception ex) { Logger.Warn("[Installer] Listed version not updated.", ex); }
        }

        public static void Remove(bool settings)
        {
            Try(() => AutostartService.RemoveFor(Environment.ProcessPath!));
            Try(RoomService.ClearFirewall);
            Try(StopDriver);
            Logger.Info("[Installer] Cleaned up.");
            if (settings) Try(() => Directory.Delete(AppPaths.UserDataDirectory, true));
        }

        /// <summary>A loaded driver would keep its file in the app folder. Other programs use the same driver from their own folders.</summary>
        private static void StopDriver()
        {
            using var key = Registry.LocalMachine.OpenSubKey(DriverKey);
            if (key?.GetValue("ImagePath") is not string path || !IsOwnDriver(path, AppPaths.AppBaseDirectory)) return;
            SystemTool.Run("sc.exe", "stop", "WinDivert");
            SystemTool.Run("sc.exe", "delete", "WinDivert");
        }

        public static bool IsOwnDriver(string imagePath, string appFolder) =>
            imagePath.Replace(@"\??\", "").StartsWith(
                Path.TrimEndingDirectorySeparator(appFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private static bool IsThisFolder(string folder) => string.Equals(
            Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(AppPaths.AppBaseDirectory),
            StringComparison.OrdinalIgnoreCase);

        private static void Try(Action step)
        {
            try { step(); }
            catch (Exception ex) { Logger.Warn("[Installer] A clean-up step failed.", ex); }
        }
    }
}
