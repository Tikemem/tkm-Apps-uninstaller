using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Scanning;

public sealed class AppUpdateScanner
{
    private static readonly Regex WingetLinePattern = new(
        @"^\s*(?<name>.+?)\s{2,}(?<id>[A-Za-z0-9_{}.\-]+)\s{2,}(?<current>[^\s]+)\s{2,}(?<available>[^\s]+)(?:\s{2,}(?<source>[^\s]+))?\s*$",
        RegexOptions.Compiled);

    public async Task<IReadOnlyList<InstalledApp>> ScanUpdatesAsync(
        IReadOnlyList<InstalledApp>? installedApps = null,
        CancellationToken cancellationToken = default)
    {
        var wingetPath = ResolveWingetPath();
        if (string.IsNullOrWhiteSpace(wingetPath))
        {
            throw new FileNotFoundException(
                "O WinGet (Gerenciador de Pacotes do Windows) não está instalado ou acessível neste computador.\n\n" +
                "Instale o pacote 'Instalador de Aplicativo' (App Installer) da Microsoft Store para habilitar a busca automática de atualizações.");
        }

        // 1. Executa 'winget list --upgrade-available --include-unknown' com aceitação automática de acordos
        var listResult = await RunWingetAsync(
            wingetPath,
            new[] { "list", "--upgrade-available", "--include-unknown", "--accept-source-agreements", "--disable-interactivity" },
            cancellationToken);

        var updates = new List<InstalledApp>();

        if (listResult.ExitCode == 0 && !string.IsNullOrWhiteSpace(listResult.Output))
        {
            updates.AddRange(ParseWingetOutput(listResult.Output));
        }

        // 2. Se a listagem retornar vazia, tenta como fallback 'winget upgrade --include-unknown'
        if (updates.Count == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var upgradeResult = await RunWingetAsync(
                wingetPath,
                new[] { "upgrade", "--include-unknown", "--accept-source-agreements", "--disable-interactivity" },
                cancellationToken);

            if (upgradeResult.ExitCode == 0 && !string.IsNullOrWhiteSpace(upgradeResult.Output))
            {
                updates.AddRange(ParseWingetOutput(upgradeResult.Output));
            }
        }

        // 3. Cruzar com os aplicativos instalados para enriquecer ícones, pastas reais, tamanho e editor
        if (installedApps != null && installedApps.Count > 0)
        {
            MatchAndEnrich(updates, installedApps);
        }

        return updates;
    }

    public static string? ResolveWingetPath()
    {
        // 1. Verificar registro do Windows (PackageRepository) - sempre acessível mesmo sem elevação
        try
        {
            using var repoKey = Registry.LocalMachine.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\PackageRepository\Packages");
            if (repoKey != null)
            {
                var packageNames = repoKey.GetSubKeyNames()
                    .Where(n => n.StartsWith("Microsoft.DesktopAppInstaller_", StringComparison.OrdinalIgnoreCase) &&
                                n.EndsWith("_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase);

                foreach (var pkg in packageNames)
                {
                    using var sub = repoKey.OpenSubKey(pkg);
                    var installPath = sub?.GetValue("Path")?.ToString();
                    if (!string.IsNullOrWhiteSpace(installPath))
                    {
                        var candidate = Path.Combine(installPath, "winget.exe");
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                }
            }
        }
        catch { }

        // 2. Verificar pasta de execução do usuário (AppData\Local\Microsoft\WindowsApps)
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var aliasPath = Path.Combine(localAppData, "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(aliasPath))
            {
                return aliasPath;
            }
        }

        // 3. Verificar variáveis de ambiente do sistema (PATH)
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var file = Path.Combine(dir.Trim(), "winget.exe");
                    if (File.Exists(file)) return file;
                }
                catch { }
            }
        }

        // 4. Verificar Program Files\WindowsApps diretamente
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            var windowsApps = Path.Combine(programFiles, "WindowsApps");
            if (Directory.Exists(windowsApps))
            {
                try
                {
                    var matching = Directory.EnumerateDirectories(windowsApps, "Microsoft.DesktopAppInstaller_*_8wekyb3d8bbwe")
                        .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase);
                    foreach (var dir in matching)
                    {
                        var candidate = Path.Combine(dir, "winget.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                }
                catch { }
            }
        }

        return null;
    }

    public static async Task<(int ExitCode, string Output, string Error)> RunWingetAsync(
        string wingetPath,
        string[] arguments,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = wingetPath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            // O executável do App Installer fica em WindowsApps. Usar a pasta
            // do projeto como working directory pode causar falha de sessão
            // ao iniciar o alias do WinGet em alguns perfis do Windows.
            WorkingDirectory = Environment.SystemDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Falha ao iniciar o processo do winget ('{wingetPath}'): {ex.Message}", ex);
        }

        var outTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        return (process.ExitCode, (await outTask).Trim(), (await errTask).Trim());
    }

    public static IEnumerable<InstalledApp> ParseWingetOutput(string output)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

        // Encontrar a linha divisória (ex: "--------------------------------------------------")
        int separatorIndex = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length >= 10 && trimmed.All(c => c == '-' || c == '—'))
            {
                separatorIndex = i;
                break;
            }
        }

        // Se encontrar cabeçalho, detectar posições de colunas
        int nameStart = 0;
        int idStart = -1;
        int versionStart = -1;
        int availableStart = -1;
        int sourceStart = -1;

        if (separatorIndex > 0)
        {
            var headerLine = lines[separatorIndex - 1];
            idStart = FindHeaderColumnIndex(headerLine, "ID", "Id");
            versionStart = FindHeaderColumnIndex(headerLine, "Versão", "Version", "Versao");
            availableStart = FindHeaderColumnIndex(headerLine, "Disponível", "Available", "Disponivel");
            sourceStart = FindHeaderColumnIndex(headerLine, "Origem", "Source");
        }

        int startIndex = separatorIndex >= 0 ? separatorIndex + 1 : 0;

        for (int i = startIndex; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;

            // Ignorar linhas de resumo no final (ex: "3 atualizações disponíveis.", "X upgrades available")
            if (line.Contains("atualizaç", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("upgrade", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("pacote", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("package", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string name = string.Empty;
            string id = string.Empty;
            string current = string.Empty;
            string available = string.Empty;

            // Tentar extração posicional quando as colunas foram detectadas com sucesso
            if (idStart > 0 && versionStart > idStart && availableStart > versionStart && line.Length >= availableStart)
            {
                try
                {
                    name = SafeSubstring(line, nameStart, idStart - nameStart).Trim();
                    id = SafeSubstring(line, idStart, versionStart - idStart).Trim();
                    current = SafeSubstring(line, versionStart, availableStart - versionStart).Trim();

                    int availableLen = sourceStart > availableStart ? sourceStart - availableStart : line.Length - availableStart;
                    available = SafeSubstring(line, availableStart, availableLen).Trim();
                }
                catch
                {
                    name = string.Empty;
                }
            }

            // Fallback via Regex se a extração posicional falhar
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(available))
            {
                var match = WingetLinePattern.Match(line);
                if (match.Success)
                {
                    name = match.Groups["name"].Value.Trim();
                    id = match.Groups["id"].Value.Trim();
                    current = match.Groups["current"].Value.Trim();
                    available = match.Groups["available"].Value.Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) continue;

            // Ignorar se o ID for o próprio cabeçalho
            if (id.Equals("ID", StringComparison.OrdinalIgnoreCase) || id.Equals("Id", StringComparison.OrdinalIgnoreCase)) continue;

            if (!seen.Add(id)) continue;

            yield return new InstalledApp
            {
                Id = id,
                DisplayName = name,
                DisplayVersion = current.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? string.Empty : current,
                AvailableVersion = available,
                Publisher = "winget",
                WingetId = id,
                Kind = AppKind.Win32Registry,
                InstallerType = InstallerType.Unknown
            };
        }
    }

    public static void MatchAndEnrich(List<InstalledApp> updates, IReadOnlyList<InstalledApp> installed)
    {
        foreach (var update in updates)
        {
            // 1. Busca exata por WingetId / Id
            var match = installed.FirstOrDefault(i =>
                string.Equals(i.Id, update.WingetId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(i.RegistryKeyPath, update.WingetId, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(update.WingetId) && i.PackageFullName != null && i.PackageFullName.Contains(update.WingetId, StringComparison.OrdinalIgnoreCase)));

            // 2. Busca exata por DisplayName
            match ??= installed.FirstOrDefault(i =>
                string.Equals(i.DisplayName, update.DisplayName, StringComparison.OrdinalIgnoreCase));

            // 3. Busca por aproximação no nome
            match ??= installed.FirstOrDefault(i =>
                !string.IsNullOrWhiteSpace(i.DisplayName) &&
                (i.DisplayName.Contains(update.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                 update.DisplayName.Contains(i.DisplayName, StringComparison.OrdinalIgnoreCase)));

            if (match != null)
            {
                if (!string.IsNullOrWhiteSpace(match.DisplayIcon)) update.DisplayIcon = match.DisplayIcon;
                if (!string.IsNullOrWhiteSpace(match.InstallLocation)) update.InstallLocation = match.InstallLocation;
                if (match.EstimatedSizeBytes > 0) update.EstimatedSizeBytes = match.EstimatedSizeBytes;
                if (match.InstallDate.HasValue) update.InstallDate = match.InstallDate;
                if (!string.IsNullOrWhiteSpace(match.Publisher) && !match.Publisher.Equals("winget", StringComparison.OrdinalIgnoreCase))
                {
                    update.Publisher = match.Publisher;
                }
                if (match.Kind != AppKind.Win32Registry) update.Kind = match.Kind;
                if (match.InstallerType != InstallerType.Unknown) update.InstallerType = match.InstallerType;
                if (!string.IsNullOrWhiteSpace(match.UninstallString)) update.UninstallString = match.UninstallString;
                if (!string.IsNullOrWhiteSpace(match.QuietUninstallString)) update.QuietUninstallString = match.QuietUninstallString;
                update.Is64Bit = match.Is64Bit;

                // Propaga os dados da atualização para a instância do aplicativo instalado
                match.WingetId = update.WingetId;
                match.AvailableVersion = update.AvailableVersion;
            }
        }
    }

    private static int FindHeaderColumnIndex(string headerLine, params string[] candidates)
    {
        foreach (var candidate in candidates)
        {
            int idx = headerLine.IndexOf(candidate, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) return idx;
        }
        return -1;
    }

    private static string SafeSubstring(string text, int start, int length)
    {
        if (start >= text.Length) return string.Empty;
        if (start + length > text.Length) return text[start..];
        return text.Substring(start, length);
    }
}
