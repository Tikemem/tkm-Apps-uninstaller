using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Uninstallation;

public record LaunchCommand(string Executable, string Arguments);

public sealed record UninstallCommandCandidate(
    LaunchCommand Command,
    InstallerType DetectedType,
    bool IsQuietCommand,
    bool PreferStandardUserContext);

public static class UninstallerDetector
{
    private static readonly Regex GuidRegex = new(@"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}", RegexOptions.Compiled);
    private static readonly string[] ExecutableExtensions = [".exe", ".msi", ".bat", ".cmd", ".vbs", ".ps1"];
    private static readonly HashSet<string> SystemHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "msiexec", "msiexec.exe",
        "rundll32", "rundll32.exe",
        "powershell", "powershell.exe",
        "pwsh", "pwsh.exe",
        "cmd", "cmd.exe",
        "wscript", "wscript.exe",
        "cscript", "cscript.exe",
        "control", "control.exe"
    };

    public static LaunchCommand? PrepareCommand(InstalledApp app, bool quiet)
    {
        var candidates = PrepareCommands(app, quiet);
        return candidates.Count > 0 ? candidates[0].Command : null;
    }

    public static IReadOnlyList<UninstallCommandCandidate> PrepareCommands(InstalledApp app, bool quiet)
    {
        var candidates = new List<UninstallCommandCandidate>();
        var isPerUserApp = IsPerUserApplication(app);

        // 1. Aplicativos Microsoft Store / AppX / MSIX
        if (app.Kind == AppKind.WindowsStoreApp && !string.IsNullOrWhiteSpace(app.PackageFullName))
        {
            var escapedFullName = app.PackageFullName.Replace("'", "''");
            var escapedFamilyPrefix = app.PackageFullName.Split('_')[0].Replace("'", "''");

            // Primeiro tenta remover para o usuário atual (sem elevação desnecessária)
            candidates.Add(new UninstallCommandCandidate(
                new LaunchCommand(
                    "powershell.exe",
                    $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Remove-AppxPackage -Package '{escapedFullName}' -ErrorAction Stop\""),
                InstallerType.AppX,
                IsQuietCommand: true,
                PreferStandardUserContext: true));

            // Fallback: busca por família/nome e remove inclusive para todos os usuários se necessário
            candidates.Add(new UninstallCommandCandidate(
                new LaunchCommand(
                    "powershell.exe",
                    $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"$pkgs = Get-AppxPackage -AllUsers | Where-Object {{ $_.PackageFullName -eq '{escapedFullName}' -or $_.Name -eq '{escapedFamilyPrefix}' }}; if ($pkgs) {{ $pkgs | Remove-AppxPackage -AllUsers -ErrorAction Stop }} else {{ Remove-AppxPackage -Package '{escapedFullName}' -AllUsers -ErrorAction Stop }}\""),
                InstallerType.AppX,
                IsQuietCommand: true,
                PreferStandardUserContext: false));

            return candidates;
        }

        // 2. MSI (Windows Installer) - verifica UninstallString, QuietUninstallString ou GUID no Registro
        var msiGuid = ExtractMsiGuid(app);
        var looksLikeMsi = app.InstallerType == InstallerType.Msi
                           || (!string.IsNullOrWhiteSpace(app.UninstallString) && app.UninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
                           || (!string.IsNullOrWhiteSpace(app.QuietUninstallString) && app.QuietUninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase));

        if (looksLikeMsi && !string.IsNullOrEmpty(msiGuid))
        {
            if (quiet)
            {
                candidates.Add(new UninstallCommandCandidate(
                    new LaunchCommand("msiexec.exe", $"/X{msiGuid} /qn /norestart"),
                    InstallerType.Msi,
                    IsQuietCommand: true,
                    PreferStandardUserContext: isPerUserApp));

                candidates.Add(new UninstallCommandCandidate(
                    new LaunchCommand("msiexec.exe", $"/X{msiGuid} /passive /norestart"),
                    InstallerType.Msi,
                    IsQuietCommand: true,
                    PreferStandardUserContext: isPerUserApp));
            }
            else
            {
                // Sempre usa /X (Desinstalar) em vez de /I (Modificar/Reparar) para garantir remoção direta
                candidates.Add(new UninstallCommandCandidate(
                    new LaunchCommand("msiexec.exe", $"/X{msiGuid}"),
                    InstallerType.Msi,
                    IsQuietCommand: false,
                    PreferStandardUserContext: isPerUserApp));
            }

            return candidates;
        }

        // 3. No modo silencioso, se existir QuietUninstallString válida e distinta de UninstallString, prioriza-a
        LaunchCommand? parsedQuiet = null;
        if (quiet && !string.IsNullOrWhiteSpace(app.QuietUninstallString))
        {
            parsedQuiet = ParseCommandLine(app.QuietUninstallString);
            if (parsedQuiet != null && IsCommandExecutableValid(parsedQuiet.Executable))
            {
                var quietNormalized = NormalizeComparison(app.QuietUninstallString);
                var normalNormalized = NormalizeComparison(app.UninstallString);
                var isDistinctFromNormal = !string.Equals(quietNormalized, normalNormalized, StringComparison.OrdinalIgnoreCase);

                if (isDistinctFromNormal)
                {
                    var quietType = DetectActualInstallerType(app, parsedQuiet.Executable, parsedQuiet.Arguments);
                    var normalizedQuiet = NormalizeExecutableWrapper(parsedQuiet, quiet: true);
                    candidates.Add(new UninstallCommandCandidate(
                        normalizedQuiet,
                        quietType,
                        IsQuietCommand: true,
                        PreferStandardUserContext: isPerUserApp));
                }
            }
        }

        // 4. Analisa UninstallString principal (e re-detecta o tipo real pelo binário)
        LaunchCommand? parsedNormal = !string.IsNullOrWhiteSpace(app.UninstallString)
            ? ParseCommandLine(app.UninstallString)
            : null;

        // Se UninstallString estiver ausente ou quebrado, procura desinstalador real em InstallLocation
        if (parsedNormal == null || !IsCommandExecutableValid(parsedNormal.Executable))
        {
            var fallbackExe = FindFallbackUninstallerInFolder(app);
            if (!string.IsNullOrWhiteSpace(fallbackExe))
            {
                parsedNormal = new LaunchCommand(fallbackExe, string.Empty);
            }
            else if (!string.IsNullOrEmpty(msiGuid) && IsRegisteredMsiProduct(msiGuid))
            {
                var msiArgs = quiet ? $"/X{msiGuid} /qn /norestart" : $"/X{msiGuid}";
                candidates.Add(new UninstallCommandCandidate(
                    new LaunchCommand("msiexec.exe", msiArgs),
                    InstallerType.Msi,
                    IsQuietCommand: quiet,
                    PreferStandardUserContext: isPerUserApp));
                return candidates;
            }
        }

        if (parsedNormal != null)
        {
            var wrappedNormal = NormalizeExecutableWrapper(parsedNormal, quiet);
            var actualType = DetectActualInstallerType(app, parsedNormal.Executable, parsedNormal.Arguments);

            if (quiet)
            {
                foreach (var quietCmd in BuildQuietVariants(parsedNormal, wrappedNormal, actualType, msiGuid))
                {
                    AddDistinctCandidate(candidates, new UninstallCommandCandidate(
                        quietCmd,
                        actualType,
                        IsQuietCommand: true,
                        PreferStandardUserContext: isPerUserApp));
                }

                // Se nenhuma QuietUninstallString existia e o instalador não é conhecido,
                // ainda permite manter o comando base caso o usuário ou fallback precise dele.
                if (candidates.Count == 0)
                {
                    AddDistinctCandidate(candidates, new UninstallCommandCandidate(
                        wrappedNormal,
                        actualType,
                        IsQuietCommand: false,
                        PreferStandardUserContext: isPerUserApp));
                }
            }
            else
            {
                // No modo padrão, garantir que WiX Burn receba /uninstall se não tiver ação explícita
                var standardCmd = wrappedNormal;
                if (actualType == InstallerType.Burn && !HasAnyArg(standardCmd.Arguments, "/uninstall", "-uninstall", "/x", "-x"))
                {
                    standardCmd = new LaunchCommand(standardCmd.Executable, AppendArguments(standardCmd.Arguments, "/uninstall"));
                }

                AddDistinctCandidate(candidates, new UninstallCommandCandidate(
                    standardCmd,
                    actualType,
                    IsQuietCommand: false,
                    PreferStandardUserContext: isPerUserApp));
            }
        }

        // Se havia QuietUninstallString idêntica à UninstallString e não entrou antes
        if (candidates.Count == 0 && parsedQuiet != null)
        {
            var actualType = DetectActualInstallerType(app, parsedQuiet.Executable, parsedQuiet.Arguments);
            AddDistinctCandidate(candidates, new UninstallCommandCandidate(
                NormalizeExecutableWrapper(parsedQuiet, quiet),
                actualType,
                IsQuietCommand: quiet,
                PreferStandardUserContext: isPerUserApp));
        }

        return candidates;
    }

    public static bool IsPerUserApplication(InstalledApp app)
    {
        if (app.Kind == AppKind.WindowsStoreApp) return true;

        var regPath = app.RegistryKeyPath ?? string.Empty;
        var isHkcu = regPath.StartsWith("CurrentUser", StringComparison.OrdinalIgnoreCase)
                     || regPath.StartsWith("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase);

        if (!isHkcu) return false;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var loc = app.InstallLocation ?? app.UninstallString ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(userProfile) && loc.Contains(userProfile, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(localAppData) && loc.Contains(localAppData, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(roamingAppData) && loc.Contains(roamingAppData, StringComparison.OrdinalIgnoreCase))
            return true;

        return true;
    }

    public static InstallerType DetectActualInstallerType(InstalledApp app, string? executablePath, string? rawArgs)
    {
        var exe = (executablePath ?? string.Empty).Trim();
        var args = (rawArgs ?? string.Empty).Trim();
        var exeName = Path.GetFileName(exe).ToLowerInvariant();
        var exeLower = exe.ToLowerInvariant();
        var argsLower = args.ToLowerInvariant();

        if (exeName is "msiexec" or "msiexec.exe" || exeLower.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            return InstallerType.Msi;

        if (exeName == "update.exe" && argsLower.Contains("--uninstall"))
            return InstallerType.Squirrel;

        if (Regex.IsMatch(exeName, @"^unins\d+\.exe$", RegexOptions.IgnoreCase))
            return InstallerType.InnoSetup;

        if (exeLower.Contains("installshield installation information"))
            return InstallerType.InstallShield;

        if (exeLower.Contains("package cache") && (argsLower.Contains("/uninstall") || GuidRegex.IsMatch(exeLower)))
            return InstallerType.Burn;

        // Inspeção rápida e segura do executável no disco (PE / FileVersionInfo + assinatura binária)
        if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe) && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(exe);
                var meta = $"{fvi.CompanyName} {fvi.ProductName} {fvi.FileDescription} {fvi.InternalName} {fvi.OriginalFilename} {fvi.Comments}".ToLowerInvariant();

                if (meta.Contains("inno setup") || meta.Contains("jr.inno.setup"))
                    return InstallerType.InnoSetup;
                if (meta.Contains("advanced installer") || meta.Contains("caphyon"))
                    return InstallerType.AdvancedInstaller;
                if (meta.Contains("wix toolset") || meta.Contains("wix burn"))
                    return InstallerType.Burn;
                if (meta.Contains("installshield"))
                    return InstallerType.InstallShield;
                if (meta.Contains("squirrel"))
                    return InstallerType.Squirrel;
                if (meta.Contains("nullsoft"))
                    return InstallerType.Nsis;
            }
            catch { }

            var binarySignature = InspectBinarySignature(exe);
            if (binarySignature != InstallerType.Unknown)
                return binarySignature;
        }

        // Fallback conservador: só confia em NSIS do RegistryScanner se não contradisser nada
        if (app.InstallerType == InstallerType.Msi) return InstallerType.Msi;
        if (app.InstallerType == InstallerType.InnoSetup) return InstallerType.InnoSetup;
        if (app.InstallerType == InstallerType.Squirrel) return InstallerType.Squirrel;
        if (app.InstallerType == InstallerType.Burn) return InstallerType.Burn;
        if (app.InstallerType == InstallerType.AdvancedInstaller) return InstallerType.AdvancedInstaller;
        if (app.InstallerType == InstallerType.InstallShield) return InstallerType.InstallShield;

        return InstallerType.Unknown;
    }

    private static InstallerType InspectBinarySignature(string exePath)
    {
        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = fs.Length;
            const int chunkSize = 512 * 1024;

            var chunks = new List<byte[]>();
            var headSize = (int)Math.Min(chunkSize, len);
            var head = new byte[headSize];
            var readHead = fs.Read(head, 0, headSize);
            if (readHead > 0) chunks.Add(head[..readHead]);

            if (len > chunkSize)
            {
                var tailSize = (int)Math.Min(chunkSize, len - headSize);
                fs.Seek(-tailSize, SeekOrigin.End);
                var tail = new byte[tailSize];
                var readTail = fs.Read(tail, 0, tailSize);
                if (readTail > 0) chunks.Add(tail[..readTail]);
            }

            foreach (var buf in chunks)
            {
                // .wixburn section header in PE
                if (ContainsAsciiOrUtf16(buf, ".wixburn") || ContainsAsciiOrUtf16(buf, "WixBundle"))
                    return InstallerType.Burn;
                if (ContainsAsciiOrUtf16(buf, "Nullsoft.InstallSystem") || ContainsAsciiOrUtf16(buf, "NullsoftInst"))
                    return InstallerType.Nsis;
                if (ContainsAsciiOrUtf16(buf, "Inno Setup") || ContainsAsciiOrUtf16(buf, "InnoSetupLdrWindow"))
                    return InstallerType.InnoSetup;
                if (ContainsAsciiOrUtf16(buf, "Advanced Installer"))
                    return InstallerType.AdvancedInstaller;
                if (ContainsAsciiOrUtf16(buf, "InstallShield"))
                    return InstallerType.InstallShield;
                if (ContainsAsciiOrUtf16(buf, "Squirrel.Update"))
                    return InstallerType.Squirrel;
            }
        }
        catch { }

        return InstallerType.Unknown;
    }

    private static IEnumerable<LaunchCommand> BuildQuietVariants(
        LaunchCommand rawCmd,
        LaunchCommand wrappedCmd,
        InstallerType type,
        string? msiGuid)
    {
        var exe = wrappedCmd.Executable;
        var args = wrappedCmd.Arguments;
        var exeName = Path.GetFileName(exe).ToLowerInvariant();
        var argsLower = args.ToLowerInvariant();

        switch (type)
        {
            case InstallerType.InnoSetup:
                yield return new LaunchCommand(exe, AppendArguments(args, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-"));
                yield break;

            case InstallerType.Nsis:
                yield return new LaunchCommand(exe, InsertNsisSilentSwitch(args));
                yield break;

            case InstallerType.Squirrel:
                yield return new LaunchCommand(exe, AppendArguments(args, "--uninstall", "-s"));
                yield break;

            case InstallerType.Burn:
                var burnArgs = HasAnyArg(args, "/uninstall", "-uninstall", "/x", "-x")
                    ? args
                    : AppendArguments(args, "/uninstall");
                yield return new LaunchCommand(exe, AppendArguments(burnArgs, "/quiet", "/norestart"));
                yield return new LaunchCommand(exe, AppendArguments(burnArgs, "/passive", "/norestart"));
                yield break;

            case InstallerType.AdvancedInstaller:
                yield return new LaunchCommand(exe, AppendArguments(args, "/exenoui", "/qn", "/norestart"));
                yield return new LaunchCommand(exe, AppendArguments(args, "/quiet", "/norestart"));
                yield break;

            case InstallerType.InstallShield:
                if (!string.IsNullOrEmpty(msiGuid) && IsRegisteredMsiProduct(msiGuid))
                {
                    yield return new LaunchCommand("msiexec.exe", $"/X{msiGuid} /qn /norestart");
                }
                if (IsInstallShieldMsiWrapper(rawCmd.Executable))
                {
                    yield return new LaunchCommand(exe, AppendArguments(args, "/s", "/v\"/qn /norestart\""));
                }
                else
                {
                    yield return new LaunchCommand(exe, AppendArguments(args, "/s", "/removeonly"));
                    yield return new LaunchCommand(exe, AppendArguments(args, "-s", "-removeonly"));
                }
                yield break;

            case InstallerType.Msi:
                if (!string.IsNullOrEmpty(msiGuid))
                {
                    yield return new LaunchCommand("msiexec.exe", $"/X{msiGuid} /qn /norestart");
                    yield return new LaunchCommand("msiexec.exe", $"/X{msiGuid} /passive /norestart");
                }
                else
                {
                    yield return new LaunchCommand(exe, AppendArguments(args, "/qn", "/norestart"));
                }
                yield break;
        }

        // Navegadores Chromium (Chrome / Edge / Brave / Opera setup.exe --uninstall)
        if (exeName == "setup.exe" && argsLower.Contains("--uninstall"))
        {
            yield return new LaunchCommand(exe, AppendArguments(args, "--force-uninstall"));
            yield break;
        }

        // Mozilla Firefox / Thunderbird helper.exe
        if (exeName == "helper.exe" && (exe.Contains("Mozilla", StringComparison.OrdinalIgnoreCase) || exe.Contains("Firefox", StringComparison.OrdinalIgnoreCase) || exe.Contains("Thunderbird", StringComparison.OrdinalIgnoreCase)))
        {
            yield return new LaunchCommand(exe, AppendArguments(args, "/S"));
            yield break;
        }

        // Qt Installer Framework
        if (exeName.Contains("maintenancetool", StringComparison.OrdinalIgnoreCase))
        {
            yield return new LaunchCommand(exe, AppendArguments(args, "purge", "-c"));
            yield break;
        }

        // Wise Installer
        if (exeName.StartsWith("unwise", StringComparison.OrdinalIgnoreCase))
        {
            yield return new LaunchCommand(exe, AppendArguments(args, "/S"));
            yield break;
        }

        // Desinstalador customizado desconhecido: verifica no binário quais flags silenciosas ele realmente entende
        if (File.Exists(rawCmd.Executable) && rawCmd.Executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var detectedFlags = DetectSupportedSilentFlagsInBinary(rawCmd.Executable);
            foreach (var flag in detectedFlags)
            {
                yield return new LaunchCommand(exe, AppendArguments(args, flag));
            }
        }
    }

    private static IReadOnlyList<string> DetectSupportedSilentFlagsInBinary(string exePath)
    {
        var flags = new List<string>();
        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = fs.Length;
            var toRead = (int)Math.Min(1024 * 1024, len);
            var buf = new byte[toRead];
            var read = fs.Read(buf, 0, toRead);
            if (read <= 0) return flags;
            var slice = buf[..read];

            if (ContainsAsciiOrUtf16(slice, "--silent")) flags.Add("--silent");
            else if (ContainsAsciiOrUtf16(slice, "/VERYSILENT")) flags.Add("/VERYSILENT");
            else if (ContainsAsciiOrUtf16(slice, "/SILENT") || ContainsAsciiOrUtf16(slice, "/silent")) flags.Add("/silent");
            else if (ContainsAsciiOrUtf16(slice, "/quiet") || ContainsAsciiOrUtf16(slice, "/QUIET")) flags.Add("/quiet");
            else if (ContainsAsciiOrUtf16(slice, "--quiet")) flags.Add("--quiet");
        }
        catch { }
        return flags;
    }

    private static bool IsInstallShieldMsiWrapper(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;

            if (Directory.EnumerateFiles(dir, "*.msi", SearchOption.TopDirectoryOnly).Any())
                return true;

            var ini = Path.Combine(dir, "Setup.ini");
            if (File.Exists(ini))
            {
                var content = File.ReadAllText(ini);
                if (content.Contains("CmdLine=", StringComparison.OrdinalIgnoreCase) || content.Contains(".msi", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static string InsertNsisSilentSwitch(string existingArgs)
    {
        var trimmed = existingArgs?.Trim() ?? string.Empty;
        if (Regex.IsMatch(trimmed, @"(^|\s)/S(\s|$)", RegexOptions.None))
            return trimmed;

        // Em NSIS, "_?=C:\Pasta" DEVE ser o último parâmetro da linha de comando.
        var dirOverrideIdx = trimmed.IndexOf("_?=", StringComparison.OrdinalIgnoreCase);
        if (dirOverrideIdx >= 0)
        {
            var before = trimmed[..dirOverrideIdx].Trim();
            var fromOverride = trimmed[dirOverrideIdx..].Trim();
            return string.IsNullOrEmpty(before)
                ? $"/S {fromOverride}"
                : $"{before} /S {fromOverride}";
        }

        return string.IsNullOrEmpty(trimmed) ? "/S" : $"{trimmed} /S";
    }

    private static LaunchCommand NormalizeExecutableWrapper(LaunchCommand cmd, bool quiet)
    {
        var exe = cmd.Executable;
        var args = cmd.Arguments;

        if (exe.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
        {
            var msiArgs = quiet ? $"/x \"{exe}\" /qn /norestart" : $"/x \"{exe}\"";
            return new LaunchCommand("msiexec.exe", msiArgs);
        }

        if (exe.EndsWith(".vbs", StringComparison.OrdinalIgnoreCase))
        {
            var vbsArgs = quiet ? $"//B //Nologo \"{exe}\" {args}".Trim() : $"\"{exe}\" {args}".Trim();
            return new LaunchCommand("wscript.exe", vbsArgs);
        }

        if (exe.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            return new LaunchCommand("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{exe}\" {args}".Trim());
        }

        if ((exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            && File.Exists(exe))
        {
            var inner = string.IsNullOrWhiteSpace(args) ? $"\"{exe}\"" : $"\"{exe}\" {args}";
            return new LaunchCommand("cmd.exe", $"/c \"{inner}\"");
        }

        return cmd;
    }

    public static LaunchCommand? ParseCommandLine(string cmdLine)
    {
        if (string.IsNullOrWhiteSpace(cmdLine)) return null;

        cmdLine = Environment.ExpandEnvironmentVariables(cmdLine).Trim();

        // Remove aspas duplas redundantes ao redor da linha inteira: ""C:\path\uninst.exe" /S"
        while (cmdLine.StartsWith("\"\"", StringComparison.Ordinal) && cmdLine.EndsWith("\"\"", StringComparison.Ordinal) && cmdLine.Length > 4)
        {
            cmdLine = cmdLine[1..^1].Trim();
        }

        if (cmdLine.StartsWith("\"\"", StringComparison.Ordinal))
        {
            var nextQuote = cmdLine.IndexOf('\"', 2);
            if (nextQuote > 2)
            {
                var innerExe = ResolveExistingPath(cmdLine.Substring(2, nextQuote - 2).Trim());
                var innerArgs = cmdLine.Length > nextQuote + 1 ? cmdLine[(nextQuote + 1)..].Trim('\"', ' ') : string.Empty;
                if (!string.IsNullOrWhiteSpace(innerExe))
                    return new LaunchCommand(innerExe, innerArgs);
            }
        }

        // 1. Caminho entre aspas no início: "C:\Path with spaces\uninstall.exe" /arg1 /arg2
        if (cmdLine.StartsWith('\"'))
        {
            var closingQuote = cmdLine.IndexOf('\"', 1);
            if (closingQuote > 1)
            {
                var exe = ResolveExistingPath(cmdLine.Substring(1, closingQuote - 1).Trim());
                var args = cmdLine.Length > closingQuote + 1 ? cmdLine[(closingQuote + 1)..].Trim() : string.Empty;
                return new LaunchCommand(exe, args);
            }
        }

        // 2. Correspondência exata se toda a string for um arquivo existente
        var resolvedWhole = ResolveExistingPath(cmdLine);
        if (File.Exists(resolvedWhole))
        {
            return new LaunchCommand(resolvedWhole, string.Empty);
        }

        // 3. Procura extensões conhecidas verificando primeiro se o arquivo REALMENTE existe no disco
        LaunchCommand? regexFallback = null;
        foreach (var ext in ExecutableExtensions)
        {
            var idx = cmdLine.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            while (idx >= 0)
            {
                var endOfExt = idx + ext.Length;
                var validBoundary = endOfExt == cmdLine.Length
                                    || char.IsWhiteSpace(cmdLine[endOfExt])
                                    || cmdLine[endOfExt] == '\"'
                                    || cmdLine[endOfExt] == ',';

                if (validBoundary)
                {
                    var candidateExe = cmdLine[..endOfExt].Trim('\"', ' ');
                    var candidateArgs = cmdLine.Length > endOfExt ? cmdLine[endOfExt..].TrimStart('\"', ' ') : string.Empty;
                    var resolvedExe = ResolveExistingPath(candidateExe);

                    if (File.Exists(resolvedExe))
                    {
                        return new LaunchCommand(resolvedExe, candidateArgs);
                    }

                    if (regexFallback == null && Regex.IsMatch(candidateExe, @"^[a-zA-Z]:\\"))
                    {
                        regexFallback = new LaunchCommand(resolvedExe, candidateArgs);
                    }
                }

                idx = cmdLine.IndexOf(ext, endOfExt, StringComparison.OrdinalIgnoreCase);
            }
        }

        if (regexFallback != null)
        {
            return regexFallback;
        }

        // 4. Binários de sistema (msiexec, rundll32, cmd, powershell, wscript, etc.)
        var firstSpace = cmdLine.IndexOf(' ');
        if (firstSpace > 0)
        {
            var exe = cmdLine[..firstSpace].Trim('\"', ' ');
            var args = cmdLine[(firstSpace + 1)..].Trim();

            if (SystemHosts.Contains(exe))
            {
                return new LaunchCommand(exe, args);
            }

            var resolved = ResolveExistingPath(exe);
            if (File.Exists(resolved))
            {
                return new LaunchCommand(resolved, args);
            }
        }

        return new LaunchCommand(ResolveExistingPath(cmdLine.Trim('\"', ' ')), string.Empty);
    }

    private static string ResolveExistingPath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return rawPath;
        if (File.Exists(rawPath)) return rawPath;

        // Alguns instaladores 32-bit gravam %ProgramFiles% ou C:\Program Files no registro WOW6432
        var pf64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        if (!string.IsNullOrEmpty(pf64) && !string.IsNullOrEmpty(pf86))
        {
            if (rawPath.StartsWith(pf64 + "\\", StringComparison.OrdinalIgnoreCase))
            {
                var swapped = string.Concat(pf86, rawPath.AsSpan(pf64.Length));
                if (File.Exists(swapped)) return swapped;
            }
            else if (rawPath.StartsWith(pf86 + "\\", StringComparison.OrdinalIgnoreCase))
            {
                var swapped = string.Concat(pf64, rawPath.AsSpan(pf86.Length));
                if (File.Exists(swapped)) return swapped;
            }
        }

        return rawPath;
    }

    private static string? FindFallbackUninstallerInFolder(InstalledApp app)
    {
        if (string.IsNullOrWhiteSpace(app.InstallLocation) || !Directory.Exists(app.InstallLocation))
            return null;

        try
        {
            var commonNames = new[]
            {
                "unins000.exe", "unins001.exe", "uninstall.exe", "uninst.exe",
                "maintenancetool.exe", "unwise.exe", "unwise32.exe"
            };

            foreach (var name in commonNames)
            {
                var candidate = Path.Combine(app.InstallLocation, name);
                if (File.Exists(candidate))
                    return candidate;
            }

            // Procura qualquer "Uninstall*.exe" na raiz da pasta de instalação
            var dynamicMatch = Directory.EnumerateFiles(app.InstallLocation, "Uninstall*.exe", SearchOption.TopDirectoryOnly)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(dynamicMatch))
                return dynamicMatch;
        }
        catch { }

        return null;
    }

    public static string? ExtractMsiGuid(InstalledApp app)
    {
        foreach (var source in new[] { app.UninstallString, app.QuietUninstallString, app.RegistryKeyPath })
        {
            if (string.IsNullOrWhiteSpace(source)) continue;
            var match = GuidRegex.Match(source);
            if (match.Success) return match.Value;
        }
        return null;
    }

    private static bool IsRegisteredMsiProduct(string guid)
    {
        try
        {
            var packed = ToMsiPackedGuid(guid);
            if (string.IsNullOrEmpty(packed)) return false;

            using var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k1 = lm.OpenSubKey($@"SOFTWARE\Classes\Installer\Products\{packed}");
            if (k1 != null) return true;

            using var cu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var k2 = cu.OpenSubKey($@"SOFTWARE\Classes\Installer\Products\{packed}");
            return k2 != null;
        }
        catch
        {
            return false;
        }
    }

    internal static string? ToMsiPackedGuid(string guid)
    {
        var hex = guid.Trim('{', '}').Replace("-", string.Empty);
        if (hex.Length != 32) return null;

        var sb = new StringBuilder(32);
        // Primeiros 3 blocos invertidos caractere a caractere (8, 4, 4)
        for (int i = 7; i >= 0; i--) sb.Append(hex[i]);
        for (int i = 11; i >= 8; i--) sb.Append(hex[i]);
        for (int i = 15; i >= 12; i--) sb.Append(hex[i]);
        // Últimos 16 dígitos invertidos em pares
        for (int i = 16; i < 32; i += 2)
        {
            sb.Append(hex[i + 1]);
            sb.Append(hex[i]);
        }
        return sb.ToString().ToUpperInvariant();
    }

    public static bool IsCommandExecutableValid(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable)) return false;
        var clean = executable.Trim('\"', ' ');
        if (SystemHosts.Contains(clean) || SystemHosts.Contains(Path.GetFileName(clean)))
            return true;
        return File.Exists(clean);
    }

    private static bool ContainsAsciiOrUtf16(byte[] data, string needle)
    {
        var ascii = Encoding.ASCII.GetBytes(needle);
        if (IndexOfBytes(data, ascii) >= 0) return true;
        var utf16 = Encoding.Unicode.GetBytes(needle);
        return IndexOfBytes(data, utf16) >= 0;
    }

    private static int IndexOfBytes(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length) return -1;
        var limit = haystack.Length - needle.Length;
        for (int i = 0; i <= limit; i++)
        {
            if (haystack[i] != needle[0]) continue;
            bool match = true;
            for (int j = 1; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }
            if (match) return i;
        }
        return -1;
    }

    private static string AppendArguments(string existing, params string[] additions)
    {
        var result = existing?.Trim() ?? string.Empty;
        foreach (var addition in additions)
        {
            if (!result.Contains(addition, StringComparison.OrdinalIgnoreCase))
            {
                result = string.IsNullOrEmpty(result) ? addition : $"{result} {addition}";
            }
        }
        return result;
    }

    private static bool HasAnyArg(string args, params string[] flags)
    {
        foreach (var f in flags)
        {
            if (args.Contains(f, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string NormalizeComparison(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : Regex.Replace(value.Trim().Replace("\"", ""), @"\s+", " ");

    private static void AddDistinctCandidate(List<UninstallCommandCandidate> list, UninstallCommandCandidate candidate)
    {
        var exists = list.Any(c =>
            string.Equals(c.Command.Executable, candidate.Command.Executable, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(c.Command.Arguments, candidate.Command.Arguments, StringComparison.OrdinalIgnoreCase));

        if (!exists)
        {
            list.Add(candidate);
        }
    }
}
