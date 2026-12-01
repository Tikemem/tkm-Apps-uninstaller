using System;
using System.IO;
using System.Text.RegularExpressions;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Uninstallation;

public record LaunchCommand(string Executable, string Arguments);

public static class UninstallerDetector
{
    public static LaunchCommand? PrepareCommand(InstalledApp app, bool quiet)
    {
        // 1. If AppX package
        if (app.Kind == AppKind.WindowsStoreApp && !string.IsNullOrWhiteSpace(app.PackageFullName))
        {
            return new LaunchCommand("powershell.exe", $"-NoProfile -Command \"Remove-AppxPackage -Package '{app.PackageFullName}'\"");
        }

        // 2. If quiet requested and QuietUninstallString exists
        if (quiet && !string.IsNullOrWhiteSpace(app.QuietUninstallString))
        {
            var quietCmd = ParseCommandLine(app.QuietUninstallString);
            if (quietCmd != null) return quietCmd;
        }

        if (string.IsNullOrWhiteSpace(app.UninstallString))
        {
            return null;
        }

        var raw = app.UninstallString.Trim();

        // 3. MSI installer
        if (app.InstallerType == InstallerType.Msi || raw.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var match = Regex.Match(raw, @"\{[0-9a-fA-F\-]{36}\}");
            if (match.Success)
            {
                var guid = match.Value;
                var msiArgs = quiet ? $"/X{guid} /qn /norestart" : $"/X{guid}";
                return new LaunchCommand("msiexec.exe", msiArgs);
            }
        }

        var parsed = ParseCommandLine(raw);
        if (parsed == null) return null;

        if (quiet)
        {
            var exeLower = parsed.Executable.ToLowerInvariant();
            var existingArgs = parsed.Arguments;

            switch (app.InstallerType)
            {
                case InstallerType.InnoSetup:
                    return new LaunchCommand(parsed.Executable, AppendArguments(existingArgs, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"));

                case InstallerType.Nsis:
                    return new LaunchCommand(parsed.Executable, AppendArguments(existingArgs, "/S"));

                case InstallerType.Squirrel:
                    return new LaunchCommand(parsed.Executable, AppendArguments(existingArgs, "--uninstall", "-s"));

                case InstallerType.InstallShield:
                    return new LaunchCommand(parsed.Executable, AppendArguments(existingArgs, "-s", "-v/qn"));

                default:
                    if (exeLower.Contains("unins000"))
                    {
                        return new LaunchCommand(parsed.Executable, AppendArguments(existingArgs, "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"));
                    }
                    break;
            }
        }

        return parsed;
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

    public static LaunchCommand? ParseCommandLine(string cmdLine)
    {
        if (string.IsNullOrWhiteSpace(cmdLine)) return null;

        cmdLine = Environment.ExpandEnvironmentVariables(cmdLine).Trim();

        // 1. Quoted string at start: "C:\Path with spaces\uninstall.exe" /arg1 /arg2
        if (cmdLine.StartsWith("\""))
        {
            var closingQuote = cmdLine.IndexOf('\"', 1);
            if (closingQuote > 0)
            {
                var exe = cmdLine.Substring(1, closingQuote - 1).Trim();
                var args = cmdLine.Length > closingQuote + 1 ? cmdLine.Substring(closingQuote + 1).Trim() : string.Empty;
                return new LaunchCommand(exe, args);
            }
        }

        // 2. Direct exact match if whole string is an existing file
        if (File.Exists(cmdLine))
        {
            return new LaunchCommand(cmdLine, string.Empty);
        }

        // 3. Search for executable extensions (.exe, .bat, .cmd)
        var extensions = new[] { ".exe", ".bat", ".cmd" };
        foreach (var ext in extensions)
        {
            var idx = cmdLine.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            while (idx >= 0)
            {
                var endOfExt = idx + ext.Length;
                var candidateExe = cmdLine[..endOfExt].Trim('\"', ' ');
                var candidateArgs = cmdLine.Length > endOfExt ? cmdLine[endOfExt..].Trim() : string.Empty;

                if (File.Exists(candidateExe))
                {
                    return new LaunchCommand(candidateExe, candidateArgs);
                }

                // If candidate starts with drive letter and has extension, it's very likely the exe path
                if (Regex.IsMatch(candidateExe, @"^[a-zA-Z]:\\"))
                {
                    return new LaunchCommand(candidateExe, candidateArgs);
                }

                idx = cmdLine.IndexOf(ext, endOfExt, StringComparison.OrdinalIgnoreCase);
            }
        }

        // 4. Check for system binaries (msiexec, rundll32, cmd, powershell)
        var firstSpace = cmdLine.IndexOf(' ');
        if (firstSpace > 0)
        {
            var exe = cmdLine[..firstSpace].Trim('\"', ' ');
            var args = cmdLine[(firstSpace + 1)..].Trim();
            var lower = exe.ToLowerInvariant();

            if (lower is "msiexec" or "msiexec.exe" or "rundll32" or "rundll32.exe" or "powershell" or "powershell.exe" or "cmd" or "cmd.exe")
            {
                return new LaunchCommand(exe, args);
            }

            if (File.Exists(exe))
            {
                return new LaunchCommand(exe, args);
            }
        }

        return new LaunchCommand(cmdLine.Trim('\"', ' '), string.Empty);
    }
}
