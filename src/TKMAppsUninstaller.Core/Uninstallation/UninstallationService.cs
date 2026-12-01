using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Uninstallation;

public class UninstallationService
{
    private readonly BrowserExtensionRemovalService _browserExtensionRemoval = new();

    public async Task<UninstallResult> UninstallAsync(InstalledApp app, bool quiet, CancellationToken cancellationToken = default)
    {
        if (app.IsBrowserExtension)
        {
            return await _browserExtensionRemoval.RemoveAsync(app, cancellationToken);
        }

        var sw = Stopwatch.StartNew();
        var cmd = UninstallerDetector.PrepareCommand(app, quiet);

        if (cmd == null || string.IsNullOrWhiteSpace(cmd.Executable))
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                IsMissingExecutable = true,
                ErrorMessage = "Comando de desinstalação não encontrado ou caminho inválido.",
                Duration = TimeSpan.Zero
            };
        }

        // Check if the file is a full path and does not exist on disk
        if (Path.IsPathRooted(cmd.Executable) && !File.Exists(cmd.Executable))
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                IsMissingExecutable = true,
                ErrorMessage = $"O arquivo do desinstalador ('{cmd.Executable}') não foi encontrado no disco. O programa pode ter sido excluído anteriormente.",
                Duration = TimeSpan.Zero
            };
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = cmd.Executable,
                Arguments = cmd.Arguments,
                UseShellExecute = true, // Enables UAC prompt elevation
                Verb = "runas"
            };

            // Set working directory to the folder containing the uninstaller
            if (Path.IsPathRooted(cmd.Executable) && File.Exists(cmd.Executable))
            {
                var workDir = Path.GetDirectoryName(cmd.Executable);
                if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir))
                {
                    psi.WorkingDirectory = workDir;
                }
            }

            using var process = new Process { StartInfo = psi };

            var started = process.Start();
            if (!started)
            {
                return new UninstallResult
                {
                    App = app,
                    Success = false,
                    ErrorMessage = "Falha ao iniciar o processo de desinstalação.",
                    Duration = sw.Elapsed
                };
            }

            // Wait for completion asynchronously with cancellation support
            await process.WaitForExitAsync(cancellationToken);
            sw.Stop();

            var exitCode = process.ExitCode;
            var success = exitCode == 0 || exitCode == 3010; // 3010: ERROR_SUCCESS_REBOOT_REQUIRED

            return new UninstallResult
            {
                App = app,
                Success = success,
                ExitCode = exitCode,
                Duration = sw.Elapsed,
                ErrorMessage = success ? null : $"Processo finalizado com código de saída {exitCode}."
            };
        }
        catch (Win32Exception winEx) when (winEx.NativeErrorCode == 2) // ERROR_FILE_NOT_FOUND
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                IsMissingExecutable = true,
                ErrorMessage = $"O sistema não encontrou o arquivo do desinstalador: '{cmd.Executable}'.",
                Duration = sw.Elapsed
            };
        }
        catch (OperationCanceledException)
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                ErrorMessage = "Operação cancelada pelo usuário.",
                Duration = sw.Elapsed
            };
        }
        catch (Exception ex)
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                ErrorMessage = ex.Message,
                Duration = sw.Elapsed
            };
        }
    }
}
