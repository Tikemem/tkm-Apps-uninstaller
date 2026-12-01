using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace TKMAppsUninstaller.Core.Utils;

public static class RestorePointHelper
{
    public static async Task<bool> CreateRestorePointAsync(string description)
    {
        return await Task.Run(() =>
        {
            try
            {
                var escapedDesc = description.Replace("\"", "\\\"");
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -Command \"Checkpoint-Computer -Description '{escapedDesc}' -RestorePointType 'APPLICATION_UNINSTALL'\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var process = Process.Start(psi);
                if (process == null) return false;

                process.WaitForExit(30000);
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        });
    }
}
