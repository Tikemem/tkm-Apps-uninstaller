using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Scanning;

public class RegistryScanner : IAppScanner
{
    private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public Task<IReadOnlyList<InstalledApp>> ScanAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<InstalledApp>>(() =>
        {
            var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);

            // Scan HKLM 64-bit
            cancellationToken.ThrowIfCancellationRequested();
            ScanHive(RegistryHive.LocalMachine, RegistryView.Registry64, apps, is64Bit: true, cancellationToken);

            // Scan HKLM 32-bit (Wow6432Node)
            if (Environment.Is64BitOperatingSystem)
            {
                ScanHive(RegistryHive.LocalMachine, RegistryView.Registry32, apps, is64Bit: false, cancellationToken);
            }

            // Scan HKCU (Current User) em ambas as visões para incluir programas
            // instalados por instaladores 32-bit e 64-bit.
            if (Environment.Is64BitOperatingSystem)
            {
                ScanHive(RegistryHive.CurrentUser, RegistryView.Registry64, apps, is64Bit: true, cancellationToken);
                ScanHive(RegistryHive.CurrentUser, RegistryView.Registry32, apps, is64Bit: false, cancellationToken);
            }
            else
            {
                ScanHive(RegistryHive.CurrentUser, RegistryView.Default, apps, is64Bit: false, cancellationToken);
            }

            var list = new List<InstalledApp>(apps.Values);
            list.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
            return list;
        }, cancellationToken);
    }

    private void ScanHive(RegistryHive hive, RegistryView view, Dictionary<string, InstalledApp> apps, bool is64Bit, CancellationToken cancellationToken)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstallKey = baseKey.OpenSubKey(UninstallSubKey);
            if (uninstallKey == null) return;

            foreach (var subKeyName in uninstallKey.GetSubKeyNames())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var subKey = uninstallKey.OpenSubKey(subKeyName);
                    if (subKey == null) continue;

                    var displayName = subKey.GetValue("DisplayName")?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(displayName))
                    {
                        // Some registry entries don't have DisplayName or are KB updates without display name
                        continue;
                    }

                    // Check if system component or parent
                    var isSystem = IsSystemComponent(subKey);
                    var parentKey = subKey.GetValue("ParentKeyName")?.ToString();
                    if (!string.IsNullOrEmpty(parentKey))
                    {
                        // It's a sub-component/update of an existing app
                        isSystem = true;
                    }

                    var uninstallString = subKey.GetValue("UninstallString")?.ToString();
                    var quietUninstallString = subKey.GetValue("QuietUninstallString")?.ToString();
                    var displayVersion = subKey.GetValue("DisplayVersion")?.ToString()?.Trim() ?? string.Empty;
                    var publisher = subKey.GetValue("Publisher")?.ToString()?.Trim() ?? string.Empty;
                    var installLocation = subKey.GetValue("InstallLocation")?.ToString()?.Trim();
                    var displayIcon = subKey.GetValue("DisplayIcon")?.ToString()?.Trim();
                    var rawInstallDate = subKey.GetValue("InstallDate")?.ToString()?.Trim();
                    var estimatedSize = GetEstimatedSize(subKey);
                    var isMsi = subKey.GetValue("WindowsInstaller") is int msiVal && msiVal == 1;

                    var appKey = $"{hive}_{view}_{subKeyName}";
                    if (apps.ContainsKey(appKey)) continue;

                    var installerType = DetectInstallerType(uninstallString, quietUninstallString, isMsi);
                    var parsedDate = ParseInstallDate(rawInstallDate);

                    var app = new InstalledApp
                    {
                        Id = appKey,
                        DisplayName = displayName,
                        DisplayVersion = displayVersion,
                        Publisher = publisher,
                        InstallDate = parsedDate,
                        EstimatedSizeBytes = estimatedSize,
                        InstallLocation = CleanPath(installLocation),
                        UninstallString = uninstallString,
                        QuietUninstallString = quietUninstallString,
                        DisplayIcon = CleanIconPath(displayIcon),
                        Kind = isSystem ? AppKind.SystemComponent : AppKind.Win32Registry,
                        InstallerType = installerType,
                        Is64Bit = is64Bit,
                        IsSystemComponent = isSystem,
                        RegistryKeyPath = $@"{hive}\{UninstallSubKey}\{subKeyName}"
                    };

                    apps[appKey] = app;
                }
                catch
                {
                    // Ignore inaccessible single keys
                }
            }
        }
        catch
        {
            // Ignore inaccessible hive
        }
    }

    private static bool IsSystemComponent(RegistryKey key)
    {
        if (key.GetValue("SystemComponent") is int sysComp && sysComp == 1) return true;
        if (key.GetValue("SystemComponent") is string s && s == "1") return true;
        return false;
    }

    private static long GetEstimatedSize(RegistryKey key)
    {
        // EstimatedSize is typically in Kilobytes
        if (key.GetValue("EstimatedSize") is int sizeInt && sizeInt > 0)
        {
            return (long)sizeInt * 1024L;
        }
        if (key.GetValue("EstimatedSize") is long sizeLong && sizeLong > 0)
        {
            return sizeLong * 1024L;
        }
        return 0;
    }

    private static DateTime? ParseInstallDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Try standard formats: yyyyMMdd, yyyy-MM-dd, dd/MM/yyyy
        string[] formats = ["yyyyMMdd", "yyyy-MM-dd", "dd/MM/yyyy", "MM/dd/yyyy", "yyyy/MM/dd"];
        if (DateTime.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            return dt;
        }
        if (DateTime.TryParse(raw, out var parsed))
        {
            return parsed;
        }
        return null;
    }

    private static InstallerType DetectInstallerType(string? uninstall, string? quietUninstall, bool isMsi)
    {
        if (isMsi) return InstallerType.Msi;

        var cmd = (uninstall ?? string.Empty).ToLowerInvariant();
        if (cmd.Contains("msiexec")) return InstallerType.Msi;
        if (cmd.Contains("unins000") || cmd.Contains("inno setup")) return InstallerType.InnoSetup;
        if (cmd.Contains("uninstall.exe") || cmd.Contains("uninst.exe")) return InstallerType.Nsis;
        if (cmd.Contains("update.exe") && cmd.Contains("--uninstall")) return InstallerType.Squirrel;
        if (cmd.Contains("setup.exe") && cmd.Contains("-runfromtemp")) return InstallerType.InstallShield;

        return InstallerType.Unknown;
    }

    private static string? CleanPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim('\"', ' ');
        return Directory.Exists(path) ? path : null;
    }

    private static string? CleanIconPath(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return null;
        icon = icon.Trim('\"', ' ');
        var commaIdx = icon.IndexOf(',');
        if (commaIdx > 0)
        {
            icon = icon[..commaIdx].Trim();
        }
        return File.Exists(icon) ? icon : null;
    }
}
