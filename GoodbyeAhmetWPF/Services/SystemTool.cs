using System.Diagnostics;
using System.IO;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>Runs a command line tool of Windows without showing a window.</summary>
    internal static class SystemTool
    {
        public static (int Code, string Output, string Error) Run(string tool, params string[] args)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool))
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var error = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, output, error.Result.Trim());
        }
    }
}
