using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using TKMAppsUninstaller.Core.Models;
using TKMAppsUninstaller.Core.Scanning;

namespace TKMAppsUninstaller.Core.Uninstallation;

public class UninstallationService
{
    private readonly BrowserExtensionRemovalService _browserExtensionRemoval = new();

    private const int ErrorFileNotFound = 2;
    private const int ErrorElevationRequired = 740;
    private const int ErrorCancelled = 1223;
    private static readonly TimeSpan SilentTimeout = TimeSpan.FromMinutes(5);

    public async Task<UninstallResult> UninstallAsync(InstalledApp app, bool quiet, CancellationToken cancellationToken = default)
    {
        if (app.IsBrowserExtension)
        {
            return await _browserExtensionRemoval.RemoveAsync(app, cancellationToken);
        }

        var sw = Stopwatch.StartNew();
        var candidates = UninstallerDetector.PrepareCommands(app, quiet);

        if (candidates.Count == 0)
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                IsMissingExecutable = true,
                RequiresForcedCleanup = true,
                ErrorMessage = "Comando de desinstalação não encontrado ou caminho inválido.",
                Duration = TimeSpan.Zero
            };
        }

        // Verifica se existe ao menos um executável válido entre os candidatos
        var validCandidates = candidates
            .Where(c => !Path.IsPathRooted(c.Command.Executable) || File.Exists(c.Command.Executable))
            .ToList();

        if (validCandidates.Count == 0)
        {
            var firstExe = candidates[0].Command.Executable;
            return new UninstallResult
            {
                App = app,
                Success = false,
                IsMissingExecutable = true,
                RequiresForcedCleanup = true,
                ErrorMessage = $"O arquivo do desinstalador ('{firstExe}') não foi encontrado no disco. O programa pode ter sido excluído anteriormente.",
                Duration = TimeSpan.Zero
            };
        }

        // Fecha processos do próprio aplicativo que possam estar bloqueando arquivos na pasta de instalação
        if (app.Kind != AppKind.WindowsStoreApp)
        {
            TerminateLockingAppProcesses(app);
        }

        UninstallResult? lastFailure = null;

        foreach (var candidate in validCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var attemptResult = await ExecuteCandidateAsync(app, candidate, quiet, cancellationToken);

            if (attemptResult.WasCancelledByUser || cancellationToken.IsCancellationRequested)
            {
                attemptResult.Duration = sw.Elapsed;
                return attemptResult;
            }

            // Se o MSI retornou 1618 (outra instalação em andamento), aguarda e tenta uma vez mais
            if (candidate.DetectedType == InstallerType.Msi && attemptResult.ExitCode == 1618)
            {
                await Task.Delay(2500, cancellationToken);
                attemptResult = await ExecuteCandidateAsync(app, candidate, quiet, cancellationToken);
            }

            // Verifica no sistema se o programa foi realmente removido
            var stillInstalled = await VerifyStillInstalledWithGraceAsync(app, cancellationToken);

            if (!stillInstalled)
            {
                return new UninstallResult
                {
                    App = app,
                    Success = true,
                    ExitCode = attemptResult.ExitCode ?? 0,
                    StillInstalled = false,
                    Duration = sw.Elapsed
                };
            }

            // Caso raro: AppX / Win32 saiu com 0 mas registro ainda está lá porque o desinstalador apenas rodou sem apagar a chave,
            // ou no modo padrão o usuário cancelou dentro do próprio assistente.
            attemptResult.Success = false;
            attemptResult.StillInstalled = true;
            attemptResult.RequiresForcedCleanup = !attemptResult.WasCancelledByUser;

            if (string.IsNullOrWhiteSpace(attemptResult.ErrorMessage))
            {
                attemptResult.ErrorMessage = attemptResult.ExitCode is int code && code != 0
                    ? $"Processo finalizado com código de saída {code}, e o aplicativo continua instalado."
                    : quiet
                        ? "O desinstalador silencioso encerrou sem remover o aplicativo."
                        : "O desinstalador foi encerrado, mas o aplicativo ainda consta como instalado.";
            }

            lastFailure = attemptResult;
        }

        sw.Stop();
        if (lastFailure != null)
        {
            lastFailure.Duration = sw.Elapsed;
            return lastFailure;
        }

        return new UninstallResult
        {
            App = app,
            Success = false,
            StillInstalled = true,
            RequiresForcedCleanup = true,
            ErrorMessage = "Não foi possível concluir a desinstalação.",
            Duration = sw.Elapsed
        };
    }

    private static async Task<UninstallResult> ExecuteCandidateAsync(
        InstalledApp app,
        UninstallCommandCandidate candidate,
        bool quiet,
        CancellationToken cancellationToken)
    {
        // Execução especial para PowerShell (AppX) sem janela e com captura de stderr
        if (app.Kind == AppKind.WindowsStoreApp &&
            candidate.Command.Executable.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
        {
            return await ExecutePowerShellAsync(app, candidate, cancellationToken);
        }

        var alreadyElevated = IsCurrentProcessElevated();
        var useRunAs = !alreadyElevated && !candidate.PreferStandardUserContext;

        var result = await StartAndWaitProcessTreeAsync(app, candidate.Command, quiet, useRunAs, cancellationToken);

        // Se tentou sem elevação (app per-user) e o Windows exigiu elevação (740), tenta automaticamente com runas
        if (!result.Success && result.ExitCode == ErrorElevationRequired && !useRunAs && !alreadyElevated)
        {
            result = await StartAndWaitProcessTreeAsync(app, candidate.Command, quiet, useRunAs: true, cancellationToken);
        }

        return result;
    }

    private static async Task<UninstallResult> ExecutePowerShellAsync(
        InstalledApp app,
        UninstallCommandCandidate candidate,
        CancellationToken cancellationToken)
    {
        var alreadyElevated = IsCurrentProcessElevated();
        var useRunAs = !alreadyElevated && !candidate.PreferStandardUserContext;

        if (!useRunAs)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = candidate.Command.Executable,
                    Arguments = candidate.Command.Arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var process = new Process { StartInfo = psi };
                if (!process.Start())
                {
                    return Failure(app, "Falha ao iniciar o PowerShell para remover o aplicativo da Loja.");
                }

                var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
                var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(SilentTimeout);

                try
                {
                    await process.WaitForExitAsync(timeoutCts.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return Failure(app, "Tempo limite excedido ao remover o aplicativo da Loja.");
                }

                var stderr = (await stderrTask).Trim();
                var stdout = (await stdoutTask).Trim();
                var exitCode = process.ExitCode;

                return new UninstallResult
                {
                    App = app,
                    Success = exitCode == 0,
                    ExitCode = exitCode,
                    ErrorMessage = exitCode == 0
                        ? null
                        : (!string.IsNullOrWhiteSpace(stderr) ? stderr : (!string.IsNullOrWhiteSpace(stdout) ? stdout : $"PowerShell retornou código {exitCode}."))
                };
            }
            catch (OperationCanceledException)
            {
                return Cancelled(app, "Operação cancelada pelo usuário.");
            }
            catch (Exception ex)
            {
                return Failure(app, ex.Message);
            }
        }

        return await StartAndWaitProcessTreeAsync(app, candidate.Command, quiet: true, useRunAs: true, cancellationToken);
    }

    private static async Task<UninstallResult> StartAndWaitProcessTreeAsync(
        InstalledApp app,
        LaunchCommand cmd,
        bool quiet,
        bool useRunAs,
        CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = cmd.Executable,
                Arguments = cmd.Arguments,
                UseShellExecute = true
            };

            if (useRunAs)
            {
                psi.Verb = "runas";
            }

            if (quiet)
            {
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.CreateNoWindow = true;
            }

            if (Path.IsPathRooted(cmd.Executable) && File.Exists(cmd.Executable))
            {
                var workDir = Path.GetDirectoryName(cmd.Executable);
                if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir))
                {
                    psi.WorkingDirectory = workDir;
                }
            }

            var launchUtc = DateTime.UtcNow;
            using var process = new Process { StartInfo = psi };

            if (!process.Start())
            {
                return Failure(app, "Falha ao iniciar o processo de desinstalação.");
            }

            var rootPid = process.Id;
            var knownTreePids = new HashSet<int> { rootPid };
            var deadline = quiet ? DateTime.UtcNow + SilentTimeout : DateTime.MaxValue;

            // Acompanha o processo principal e filhos (ex: NSIS Au_.exe, Inno _iu*.tmp, InstallShield/Burn)
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                CollectDescendantPids(knownTreePids);
                CollectTempChildUninstallers(app, launchUtc, knownTreePids);

                if (process.HasExited && !HasAnyLiveProcess(knownTreePids, rootPid))
                {
                    break;
                }

                if (quiet && DateTime.UtcNow >= deadline)
                {
                    TerminatePidSet(knownTreePids);
                    return Failure(app, "Tempo limite excedido aguardando o desinstalador silencioso.");
                }

                await Task.Delay(300, cancellationToken);
            }

            var exitCode = process.ExitCode;
            var ok = exitCode == 0 || exitCode == 3010 || exitCode == 1641;

            return new UninstallResult
            {
                App = app,
                Success = ok,
                ExitCode = exitCode,
                ErrorMessage = ok ? null : $"Processo finalizado com código de saída {exitCode}."
            };
        }
        catch (Win32Exception winEx) when (winEx.NativeErrorCode == ErrorFileNotFound)
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                IsMissingExecutable = true,
                RequiresForcedCleanup = true,
                ErrorMessage = $"O sistema não encontrou o arquivo do desinstalador: '{cmd.Executable}'."
            };
        }
        catch (Win32Exception winEx) when (winEx.NativeErrorCode == ErrorElevationRequired)
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                ExitCode = ErrorElevationRequired,
                ErrorMessage = "O desinstalador requer privilégios de administrador."
            };
        }
        catch (Win32Exception winEx) when (winEx.NativeErrorCode == ErrorCancelled)
        {
            return new UninstallResult
            {
                App = app,
                Success = false,
                WasCancelledByUser = true,
                ErrorMessage = "Elevação (UAC) recusada pelo usuário."
            };
        }
        catch (OperationCanceledException)
        {
            return Cancelled(app, "Operação cancelada pelo usuário.");
        }
        catch (Exception ex)
        {
            return Failure(app, ex.Message);
        }
    }

    private static async Task<bool> VerifyStillInstalledWithGraceAsync(InstalledApp app, CancellationToken cancellationToken)
    {
        for (int i = 0; i < 4; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsAppStillInstalled(app))
            {
                return false;
            }
            if (i < 3)
            {
                await Task.Delay(350, cancellationToken);
            }
        }
        return IsAppStillInstalled(app);
    }

    public static bool IsAppStillInstalled(InstalledApp app)
    {
        if (app.Kind == AppKind.WindowsStoreApp && !string.IsNullOrWhiteSpace(app.PackageFullName))
        {
            return IsAppxInstalled(app.PackageFullName);
        }

        if (!string.IsNullOrWhiteSpace(app.RegistryKeyPath))
        {
            var preferredView = app.Is64Bit ? RegistryView.Registry64 : RegistryView.Registry32;
            if (LeftoverScanner.RegistryKeyExists(app.RegistryKeyPath, preferredView))
            {
                return true;
            }
            return false;
        }

        if (!string.IsNullOrWhiteSpace(app.InstallLocation) && Directory.Exists(app.InstallLocation))
        {
            return true;
        }

        return false;
    }

    private static bool IsAppxInstalled(string packageFullName)
    {
        try
        {
            var escaped = packageFullName.Replace("'", "''");
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"if (Get-AppxPackage -Name '*' | Where-Object {{ $_.PackageFullName -eq '{escaped}' }}) {{ exit 1 }} else {{ exit 0 }}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return true;
            if (!proc.WaitForExit(8000))
            {
                try { proc.Kill(); } catch { }
                return true;
            }
            return proc.ExitCode != 0;
        }
        catch
        {
            return true;
        }
    }

    public static void TerminateLockingAppProcesses(InstalledApp app)
    {
        if (string.IsNullOrWhiteSpace(app.InstallLocation) || !Directory.Exists(app.InstallLocation))
            return;

        if (LeftoverScanner.IsProtectedSystemPath(app.InstallLocation))
            return;

        var normalizedInstallDir = Path.GetFullPath(app.InstallLocation).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                   + Path.DirectorySeparatorChar;
        var currentPid = Environment.ProcessId;
        var ownDir = AppContext.BaseDirectory;

        if (!string.IsNullOrWhiteSpace(ownDir) &&
            normalizedInstallDir.StartsWith(ownDir, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var toClose = new List<Process>();

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id == currentPid || proc.Id <= 4)
                {
                    proc.Dispose();
                    continue;
                }

                var exePath = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(exePath) &&
                    exePath.StartsWith(normalizedInstallDir, StringComparison.OrdinalIgnoreCase))
                {
                    toClose.Add(proc);
                }
                else
                {
                    proc.Dispose();
                }
            }
            catch
            {
                proc.Dispose();
            }
        }

        foreach (var proc in toClose)
        {
            try
            {
                if (proc.MainWindowHandle != IntPtr.Zero)
                {
                    proc.CloseMainWindow();
                    if (proc.WaitForExit(1500))
                    {
                        continue;
                    }
                }

                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static void CollectDescendantPids(HashSet<int> knownPids)
    {
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE) return;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (!Process32First(snapshot, ref entry)) return;

            var pairs = new List<(int Pid, int ParentPid)>();
            do
            {
                pairs.Add(((int)entry.th32ProcessID, (int)entry.th32ParentProcessID));
            }
            while (Process32Next(snapshot, ref entry));

            bool added;
            do
            {
                added = false;
                foreach (var (pid, ppid) in pairs)
                {
                    if (pid > 4 && knownPids.Contains(ppid) && knownPids.Add(pid))
                    {
                        added = true;
                    }
                }
            }
            while (added);
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }

    private static void CollectTempChildUninstallers(InstalledApp app, DateTime launchUtc, HashSet<int> knownPids)
    {
        var tempDir = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        var installDir = app.InstallLocation?.TrimEnd(Path.DirectorySeparatorChar);

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4 || proc.Id == Environment.ProcessId || knownPids.Contains(proc.Id))
                    continue;

                if (proc.StartTime.ToUniversalTime() < launchUtc.AddSeconds(-2))
                    continue;

                var exePath = proc.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(exePath))
                    continue;

                var fileName = Path.GetFileName(exePath);

                // Padrões clássicos de desinstaladores temporários auto-copiados (NSIS Au_.exe, Inno _iu*.tmp, etc.)
                var isTempUninstaller =
                    exePath.StartsWith(tempDir, StringComparison.OrdinalIgnoreCase) &&
                    (fileName.Equals("Au_.exe", StringComparison.OrdinalIgnoreCase) ||
                     fileName.StartsWith("_iu", StringComparison.OrdinalIgnoreCase) ||
                     fileName.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ||
                     fileName.Contains("uninst", StringComparison.OrdinalIgnoreCase));

                var isInInstallDir =
                    !string.IsNullOrWhiteSpace(installDir) &&
                    exePath.StartsWith(installDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    (fileName.Contains("unins", StringComparison.OrdinalIgnoreCase) ||
                     fileName.Contains("setup", StringComparison.OrdinalIgnoreCase));

                if (isTempUninstaller || isInInstallDir)
                {
                    knownPids.Add(proc.Id);
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static bool HasAnyLiveProcess(HashSet<int> pids, int excludePid)
    {
        foreach (var pid in pids)
        {
            if (pid == excludePid) continue;
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!p.HasExited) return true;
            }
            catch { }
        }
        return false;
    }

    private static void TerminatePidSet(HashSet<int> pids)
    {
        foreach (var pid in pids)
        {
            if (pid <= 4 || pid == Environment.ProcessId) continue;
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!p.HasExited) p.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static UninstallResult Failure(InstalledApp app, string message) => new()
    {
        App = app,
        Success = false,
        RequiresForcedCleanup = true,
        ErrorMessage = message
    };

    private static UninstallResult Cancelled(InstalledApp app, string message) => new()
    {
        App = app,
        Success = false,
        WasCancelledByUser = true,
        ErrorMessage = message
    };

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
