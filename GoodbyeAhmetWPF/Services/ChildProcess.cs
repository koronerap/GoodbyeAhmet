using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>Helpers for the programs this app runs in the background.</summary>
    internal static class ChildProcess
    {
        /// <summary>Removes copies of our own <paramref name="exePath"/> left over from a crash.</summary>
        public static void KillOrphans(string exePath)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(exePath);
            foreach (var p in Process.GetProcessesByName(name))
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* not ours to inspect */ }

                if (string.Equals(path, exePath, StringComparison.OrdinalIgnoreCase))
                {
                    Kill(p);
                }
                else
                {
                    Logger.Warn($"Another {name} is running (pid {p.Id}, {path ?? "unknown path"}).");
                    p.Dispose();
                }
            }
        }

        public static void Kill(Process p)
        {
            try
            {
                p.Kill();
                p.WaitForExit(3000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                Logger.Debug($"Kill skipped: {ex.Message}");
            }
            finally
            {
                p.Dispose();
            }
        }

        /// <summary>
        /// Makes Windows end the process when this app ends for any reason, even a crash.
        /// </summary>
        public static void EndWithApp(Process p)
        {
            if (!AssignProcessToJobObject(Job.Value, p.SafeHandle)) throw new Win32Exception();
        }

        private static readonly Lazy<SafeFileHandle> Job = new(() =>
        {
            var job = CreateJobObjectW(IntPtr.Zero, null);
            var limits = new ExtendedLimits { LimitFlags = KillOnJobClose };
            if (job.IsInvalid || !SetInformationJobObject(job, ExtendedLimitInformation, limits, Marshal.SizeOf<ExtendedLimits>()))
                throw new Win32Exception();
            return job;
        });

        private const uint KillOnJobClose = 0x2000;
        private const int ExtendedLimitInformation = 9;

        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass, SchedulingClass;
            public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
            public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, in ExtendedLimits info, int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    }
}
