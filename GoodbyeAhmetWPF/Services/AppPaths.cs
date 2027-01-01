using System;
using System.IO;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>
    /// Central provider for per-user data paths.
    /// Storing settings/cache under %LOCALAPPDATA% prevents one user from
    /// reading or sabotaging another user's configuration on shared installs,
    /// and avoids permission issues writing under Program Files.
    /// </summary>
    public static class AppPaths
    {
        private static readonly Lazy<string> _userDataDir = new(InitializeUserDataDir);

        /// <summary>Per-user data directory (created on first access).</summary>
        public static string UserDataDirectory => _userDataDir.Value;

        public static string SettingsFilePath => Path.Combine(UserDataDirectory, "settings.json");
        public static string TargetListPath => Path.Combine(UserDataDirectory, "target_sites.txt");
        public static string RoomRulesPath => Path.Combine(UserDataDirectory, "room_rules.toml");

        /// <summary>Read-only directory shipped with the app (essentials/goodbyedpi/etc.).</summary>
        public static string AppBaseDirectory => AppDomain.CurrentDomain.BaseDirectory;
        public static string EasyTierDirectory => Path.Combine(AppBaseDirectory, "essentials", "easytier");

        /// <summary>Tells a development copy apart, so that it runs beside the real one and has its own sign-in task.</summary>
        public static string InstanceSuffix { get; } =
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GOODBYEAHMET_DATA")) ? "" : "_dev";

        private static string InitializeUserDataDir()
        {
            // Lets a development build run without touching the real settings.
            var overrideDir = Environment.GetEnvironmentVariable("GOODBYEAHMET_DATA");
            if (!string.IsNullOrWhiteSpace(overrideDir))
            {
                Directory.CreateDirectory(overrideDir);
                return overrideDir;
            }

            string baseDir;
            try
            {
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(baseDir))
                    baseDir = AppContext.BaseDirectory;
            }
            catch
            {
                baseDir = AppContext.BaseDirectory;
            }

            var dir = Path.Combine(baseDir, "GoodbyeAhmet");
            try { Directory.CreateDirectory(dir); }
            catch (Exception ex)
            {
                Logger.Warn($"Could not create user data directory '{dir}'.", ex);
            }
            return dir;
        }
    }
}
