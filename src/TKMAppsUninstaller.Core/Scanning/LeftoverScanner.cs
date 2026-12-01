using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using TKMAppsUninstaller.Core.Models;
using TKMAppsUninstaller.Core.Uninstallation;

namespace TKMAppsUninstaller.Core.Scanning;

public class LeftoverScanner
{
    private static readonly HashSet<string> BlacklistedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "System32", "SysWOW64", "Common Files", "Program Files", "AppData",
        "Local", "Roaming", "LocalLow", "Default", "All Users", "Temp", "Desktop", "Documents",
        "Downloads", "Intel", "AMD", "NVIDIA", "Google", "Apple", "Steam"
    };

    public Task<IReadOnlyList<LeftoverItem>> ScanLeftoversAsync(InstalledApp app, CancellationToken cancellationToken = default)
    {
        if (app.IsBrowserExtension)
        {
            return Task.Run<IReadOnlyList<LeftoverItem>>(() => ScanBrowserExtensionLeftovers(app, cancellationToken), cancellationToken);
        }

        return Task.Run<IReadOnlyList<LeftoverItem>>(() =>
        {
            var results = new List<LeftoverItem>();
            var name = SanitizeSearchName(app.DisplayName);
            var publisher = SanitizeSearchName(app.Publisher);

            if (string.IsNullOrWhiteSpace(name) || name.Length < 3 || BlacklistedNames.Contains(name))
            {
                return results;
            }

            // 1. Check InstallLocation
            if (!string.IsNullOrWhiteSpace(app.InstallLocation) && Directory.Exists(app.InstallLocation))
            {
                if (!IsSystemFolder(app.InstallLocation))
                {
                    results.Add(new LeftoverItem
                    {
                        Path = app.InstallLocation,
                        ItemType = LeftoverType.Directory,
                        Safety = SafetyLevel.Safe,
                        Description = "Pasta principal de instalação restante",
                        SizeBytes = CalculateDirectorySize(app.InstallLocation)
                    });
                }
            }

            // 2. Scan standard AppData and ProgramData folders
            var searchRoots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            foreach (var root in searchRoots.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FindMatchingFolders(root, name, publisher, results);
            }

            // 3. Scan Registry for leftover keys
            ScanRegistryLeftovers(name, publisher, results);

            // 4. Check if the Uninstall registry key itself was left behind
            if (!string.IsNullOrWhiteSpace(app.RegistryKeyPath))
            {
                CheckUninstallRegistryKey(app.RegistryKeyPath, results);
            }

            return results;
        }, cancellationToken);
    }

    private static void FindMatchingFolders(string root, string appName, string? publisher, List<LeftoverItem> results)
    {
        try
        {
            var directories = Directory.GetDirectories(root);
            foreach (var dir in directories)
            {
                var dirName = Path.GetFileName(dir);
                if (BlacklistedNames.Contains(dirName))
                {
                    // If directory is publisher (e.g. AppData\Local\Vendor), check inside for appName
                    if (!string.IsNullOrWhiteSpace(publisher) && dirName.Contains(publisher, StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var subDirs = Directory.GetDirectories(dir);
                            foreach (var sub in subDirs)
                            {
                                var subName = Path.GetFileName(sub);
                                if (subName.Contains(appName, StringComparison.OrdinalIgnoreCase))
                                {
                                    results.Add(new LeftoverItem
                                    {
                                        Path = sub,
                                        ItemType = LeftoverType.Directory,
                                        Safety = SafetyLevel.Safe,
                                        Description = "Pasta residual do aplicativo no perfil",
                                        SizeBytes = CalculateDirectorySize(sub)
                                    });
                                }
                            }
                        }
                        catch { }
                    }
                    continue;
                }

                if (dirName.Equals(appName, StringComparison.OrdinalIgnoreCase) ||
                    (dirName.Contains(appName, StringComparison.OrdinalIgnoreCase) && dirName.Length <= appName.Length + 6))
                {
                    results.Add(new LeftoverItem
                    {
                        Path = dir,
                        ItemType = LeftoverType.Directory,
                        Safety = SafetyLevel.Safe,
                        Description = "Pasta residual de dados/cache do programa",
                        SizeBytes = CalculateDirectorySize(dir)
                    });
                }
            }
        }
        catch
        {
            // Ignore permission denied on root
        }
    }

    private static void ScanRegistryLeftovers(string appName, string? publisher, List<LeftoverItem> results)
    {
        CheckRegistrySubKey(Registry.CurrentUser, @"Software", appName, results);
        CheckRegistrySubKey(Registry.LocalMachine, @"Software", appName, results);
        CheckRegistrySubKey(Registry.LocalMachine, @"Software\Wow6432Node", appName, results);

        if (!string.IsNullOrWhiteSpace(publisher) && !BlacklistedNames.Contains(publisher))
        {
            CheckRegistryPublisherKey(Registry.CurrentUser, $@"Software\{publisher}", appName, results);
            CheckRegistryPublisherKey(Registry.LocalMachine, $@"Software\{publisher}", appName, results);
        }
    }

    private static void CheckRegistrySubKey(RegistryKey root, string subPath, string appName, List<LeftoverItem> results)
    {
        try
        {
            using var baseKey = root.OpenSubKey(subPath);
            if (baseKey == null) return;

            foreach (var keyName in baseKey.GetSubKeyNames())
            {
                if (keyName.Equals(appName, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new LeftoverItem
                    {
                        Path = $@"{root.Name}\{subPath}\{keyName}",
                        ItemType = LeftoverType.RegistryKey,
                        Safety = SafetyLevel.Safe,
                        Description = "Chave de configuração residual no Registro"
                    });
                }
            }
        }
        catch { }
    }

    private static void CheckRegistryPublisherKey(RegistryKey root, string publisherSubPath, string appName, List<LeftoverItem> results)
    {
        try
        {
            using var pubKey = root.OpenSubKey(publisherSubPath);
            if (pubKey == null) return;

            foreach (var keyName in pubKey.GetSubKeyNames())
            {
                if (keyName.Contains(appName, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new LeftoverItem
                    {
                        Path = $@"{root.Name}\{publisherSubPath}\{keyName}",
                        ItemType = LeftoverType.RegistryKey,
                        Safety = SafetyLevel.Safe,
                        Description = "Subchave de registro residual do aplicativo"
                    });
                }
            }
        }
        catch { }
    }

    private static void CheckUninstallRegistryKey(string fullKeyPath, List<LeftoverItem> results)
    {
        try
        {
            // fullKeyPath e.g. HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\Uninstall\{GUID}
            var parts = fullKeyPath.Split('\\', 2);
            if (parts.Length < 2) return;

            var rootHive = parts[0].ToUpperInvariant() switch
            {
                "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
                "HKEY_CURRENT_USER" => Registry.CurrentUser,
                _ => null
            };

            if (rootHive == null) return;

            using var key = rootHive.OpenSubKey(parts[1]);
            if (key != null)
            {
                results.Add(new LeftoverItem
                {
                    Path = fullKeyPath,
                    ItemType = LeftoverType.RegistryKey,
                    Safety = SafetyLevel.Safe,
                    Description = "Entrada residual de desinstalação no Registro do Windows"
                });
            }
        }
        catch { }
    }

    public static bool DeleteUninstallEntry(InstalledApp app)
    {
        if (string.IsNullOrWhiteSpace(app.RegistryKeyPath)) return false;
        var item = new LeftoverItem
        {
            Path = app.RegistryKeyPath,
            ItemType = LeftoverType.RegistryKey,
            Description = "Entrada órfã no Registro"
        };
        return DeleteLeftover(item, out _);
    }

    public static bool DeleteLeftover(LeftoverItem item, out string? error)
    {
        error = null;
        try
        {
            if (item.ItemType == LeftoverType.Directory)
            {
                if (Directory.Exists(item.Path))
                {
                    Directory.Delete(item.Path, recursive: true);
                    return true;
                }
            }
            else if (item.ItemType == LeftoverType.File)
            {
                if (File.Exists(item.Path))
                {
                    File.Delete(item.Path);
                    return true;
                }
            }
            else if (item.ItemType == LeftoverType.RegistryKey)
            {
                return DeleteRegistryKeyByPath(item.Path);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool DeleteRegistryKeyByPath(string fullPath)
    {
        var parts = fullPath.Split('\\', 2);
        if (parts.Length < 2) return false;

        var root = parts[0].ToUpperInvariant() switch
        {
            "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
            "HKEY_CURRENT_USER" => Registry.CurrentUser,
            _ => null
        };
        if (root == null) return false;

        var lastSlash = parts[1].LastIndexOf('\\');
        if (lastSlash < 0) return false;

        var parentPath = parts[1][..lastSlash];
        var subKeyName = parts[1][(lastSlash + 1)..];

        using var parentKey = root.OpenSubKey(parentPath, writable: true);
        if (parentKey != null)
        {
            parentKey.DeleteSubKeyTree(subKeyName, throwOnMissingSubKey: false);
            return true;
        }
        return false;
    }

    private static string SanitizeSearchName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var clean = RegexStripVersion(raw);
        return clean.Trim();
    }

    private static string RegexStripVersion(string name)
    {
        // Remove trailing versions like " v1.2.3" or " 64-bit" or " (x64)"
        name = System.Text.RegularExpressions.Regex.Replace(name, @"\s*(v?\d+(\.\d+)+|64-bit|32-bit|\(x86\)|\(x64\))\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return name;
    }

    private static bool IsSystemFolder(string path)
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

        return path.Equals(winDir, StringComparison.OrdinalIgnoreCase) ||
               path.Equals(progFiles, StringComparison.OrdinalIgnoreCase) ||
               path.Equals(sys32, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<LeftoverItem> ScanBrowserExtensionLeftovers(InstalledApp app, CancellationToken cancellationToken)
    {
        var results = new List<LeftoverItem>();

        BrowserExtensionRemovalService.ExtractExtensionDetails(
            app,
            out var browserName,
            out var profileDirectory,
            out var extensionId,
            out var extensionDirectory,
            out var isFirefox);

        // 1. Verificar pasta principal ou arquivo .xpi
        if (!string.IsNullOrWhiteSpace(extensionDirectory) && Directory.Exists(extensionDirectory))
        {
            results.Add(new LeftoverItem
            {
                Path = extensionDirectory,
                ItemType = LeftoverType.Directory,
                Safety = SafetyLevel.Safe,
                Description = "Pasta residual da extensão do navegador",
                SizeBytes = CalculateDirectorySize(extensionDirectory)
            });
        }
        else if (!string.IsNullOrWhiteSpace(app.InstallLocation))
        {
            if (Directory.Exists(app.InstallLocation))
            {
                results.Add(new LeftoverItem
                {
                    Path = app.InstallLocation,
                    ItemType = LeftoverType.Directory,
                    Safety = SafetyLevel.Safe,
                    Description = "Pasta residual da extensão",
                    SizeBytes = CalculateDirectorySize(app.InstallLocation)
                });
            }
            else if (File.Exists(app.InstallLocation))
            {
                results.Add(new LeftoverItem
                {
                    Path = app.InstallLocation,
                    ItemType = LeftoverType.File,
                    Safety = SafetyLevel.Safe,
                    Description = "Arquivo residual da extensão",
                    SizeBytes = new FileInfo(app.InstallLocation).Length
                });
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. Verificar pastas de dados locais e sincronizados no perfil
        if (!string.IsNullOrWhiteSpace(profileDirectory) && Directory.Exists(profileDirectory) && !string.IsNullOrWhiteSpace(extensionId))
        {
            var subDirs = new[]
            {
                Path.Combine(profileDirectory, "Local Extension Settings", extensionId),
                Path.Combine(profileDirectory, "Sync Extension Settings", extensionId),
                Path.Combine(profileDirectory, "Managed Extension Settings", extensionId),
                Path.Combine(profileDirectory, "Storage", "ext", extensionId)
            };

            foreach (var dir in subDirs)
            {
                if (Directory.Exists(dir))
                {
                    results.Add(new LeftoverItem
                    {
                        Path = dir,
                        ItemType = LeftoverType.Directory,
                        Safety = SafetyLevel.Safe,
                        Description = "Dados residuais e configurações sincronizadas da extensão",
                        SizeBytes = CalculateDirectorySize(dir)
                    });
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 3. Verificar chaves de registro externas que forçam reinstalação
        if (!string.IsNullOrWhiteSpace(extensionId))
        {
            var registryPaths = new[]
            {
                (@"HKEY_CURRENT_USER\Software\Google\Chrome\Extensions", Registry.CurrentUser, @"Software\Google\Chrome\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\Google\Chrome\Extensions", Registry.LocalMachine, @"Software\Google\Chrome\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\WOW6432Node\Google\Chrome\Extensions", Registry.LocalMachine, @"Software\WOW6432Node\Google\Chrome\Extensions"),
                (@"HKEY_CURRENT_USER\Software\Microsoft\Edge\Extensions", Registry.CurrentUser, @"Software\Microsoft\Edge\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\Microsoft\Edge\Extensions", Registry.LocalMachine, @"Software\Microsoft\Edge\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\WOW6432Node\Microsoft\Edge\Extensions", Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Edge\Extensions"),
                (@"HKEY_CURRENT_USER\Software\BraveSoftware\Brave\Extensions", Registry.CurrentUser, @"Software\BraveSoftware\Brave\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\BraveSoftware\Brave\Extensions", Registry.LocalMachine, @"Software\BraveSoftware\Brave\Extensions")
            };

            foreach (var (fullPrefix, hive, subKey) in registryPaths)
            {
                try
                {
                    using var key = hive.OpenSubKey($@"{subKey}\{extensionId}");
                    if (key != null)
                    {
                        results.Add(new LeftoverItem
                        {
                            Path = $@"{fullPrefix}\{extensionId}",
                            ItemType = LeftoverType.RegistryKey,
                            Safety = SafetyLevel.Safe,
                            Description = "Chave de instalação externa da extensão no Registro"
                        });
                    }
                }
                catch { }
            }
        }

        return results;
    }

    private static long CalculateDirectorySize(string path)
    {
        try
        {
            var di = new DirectoryInfo(path);
            return di.EnumerateFiles("*", SearchOption.AllDirectories).Sum(fi => fi.Length);
        }
        catch
        {
            return 0;
        }
    }
}
