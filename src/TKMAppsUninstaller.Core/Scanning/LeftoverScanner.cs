using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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
        "Microsoft", "Windows", "System32", "SysWOW64", "Common Files", "Program Files", "Program Files (x86)",
        "AppData", "Local", "Roaming", "LocalLow", "Default", "All Users", "Public", "ProgramData",
        "Temp", "Tmp", "Desktop", "Documents", "Downloads", "Start Menu", "Programs",
        "Intel", "AMD", "NVIDIA", "Google", "Apple", "Steam", "Valve", "Epic Games", "Riot Games",
        "Unknown", "Desconhecido", "App", "Client", "Launcher", "Setup", "Installer", "Update", "Updater",
        "Service", "Helper", "Viewer", "Player", "Manager", "Tool", "Tools", "Bin", "Data", "Common"
    };

    private static readonly HashSet<string> GenericExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "uninstall", "uninst", "unins000", "unins001", "setup", "install", "installer", "update", "updater",
        "helper", "launcher", "msiexec", "rundll32", "cmd", "powershell", "pwsh", "wscript", "cscript",
        "crashreporter", "crashpad_handler", "maintenancetool", "unwise", "unwise32"
    };

    private sealed class AppSearchProfile
    {
        public string PrimaryName { get; init; } = string.Empty;
        public List<string> NameVariants { get; init; } = new();
        public string Publisher { get; init; } = string.Empty;
        public string? InstallLocation { get; init; }
        public string? InstallFolderName { get; init; }
        public List<string> Guids { get; init; } = new();
        public List<string> PackedGuids { get; init; } = new();
        public List<string> ExecutableNames { get; init; } = new();
    }

    public Task<IReadOnlyList<LeftoverItem>> ScanLeftoversAsync(InstalledApp app, CancellationToken cancellationToken = default)
    {
        if (app.IsBrowserExtension)
        {
            return Task.Run<IReadOnlyList<LeftoverItem>>(() => ScanBrowserExtensionLeftovers(app, cancellationToken), cancellationToken);
        }

        if (app.Kind == AppKind.WindowsStoreApp)
        {
            return Task.Run<IReadOnlyList<LeftoverItem>>(() => ScanAppxLeftovers(app, cancellationToken), cancellationToken);
        }

        return Task.Run<IReadOnlyList<LeftoverItem>>(() =>
        {
            var results = new List<LeftoverItem>();
            var profile = BuildSearchProfile(app);

            if (string.IsNullOrWhiteSpace(profile.PrimaryName) &&
                string.IsNullOrWhiteSpace(profile.InstallLocation) &&
                profile.Guids.Count == 0)
            {
                return results;
            }

            // 1. Pasta principal de instalação (InstallLocation)
            if (!string.IsNullOrWhiteSpace(profile.InstallLocation) && Directory.Exists(profile.InstallLocation))
            {
                if (!IsProtectedSystemPath(profile.InstallLocation))
                {
                    results.Add(new LeftoverItem
                    {
                        Path = profile.InstallLocation,
                        ItemType = LeftoverType.Directory,
                        Safety = SafetyLevel.Safe,
                        Description = "Pasta principal de instalação restante",
                        SizeBytes = CalculateDirectorySize(profile.InstallLocation)
                    });
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 2. Varredura profunda de diretórios (AppData, LocalLow, ProgramData, Program Files, Common Files)
            ScanFileSystemRoots(profile, results, cancellationToken);

            // 3. Caches de instaladores (InstallShield Installation Information & WiX Burn Package Cache)
            ScanInstallerCaches(profile, results, cancellationToken);

            // 4. Atalhos residuais (Menu Iniciar, Área de Trabalho, Barra de Tarefas)
            ScanShortcuts(profile, results, cancellationToken);

            // 5. Temporários e Prefetch
            ScanTempAndPrefetch(profile, results, cancellationToken);

            // 6. Varredura profunda do Registro (64-bit e 32-bit, Uninstall, Software, Run, App Paths, Services, MSI, Shell, MUICache)
            ScanRegistryLeftovers(app, profile, results, cancellationToken);

            return DeduplicateAndSort(results);
        }, cancellationToken);
    }

    private static AppSearchProfile BuildSearchProfile(InstalledApp app)
    {
        var primaryName = SanitizeSearchName(app.DisplayName);
        var publisher = SanitizePublisher(app.Publisher);

        var nameVariants = new List<string>();
        if (!string.IsNullOrWhiteSpace(primaryName) && primaryName.Length >= 3 && !BlacklistedNames.Contains(primaryName))
        {
            nameVariants.Add(primaryName);
            var compact = Regex.Replace(primaryName, @"\s+", string.Empty);
            if (compact.Length >= 5 && !compact.Equals(primaryName, StringComparison.OrdinalIgnoreCase) && !BlacklistedNames.Contains(compact))
            {
                nameVariants.Add(compact);
            }
        }

        string? installLoc = null;
        string? installFolderName = null;
        if (!string.IsNullOrWhiteSpace(app.InstallLocation) && !IsProtectedSystemPath(app.InstallLocation))
        {
            installLoc = Path.GetFullPath(app.InstallLocation).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var folder = Path.GetFileName(installLoc);
            if (!string.IsNullOrWhiteSpace(folder) && folder.Length >= 4 && !BlacklistedNames.Contains(folder))
            {
                installFolderName = folder;
                if (!nameVariants.Contains(folder, StringComparer.OrdinalIgnoreCase))
                {
                    nameVariants.Add(folder);
                }
            }
        }

        var guids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packedGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var guidRegex = new Regex(@"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}");

        foreach (var src in new[] { app.RegistryKeyPath, app.UninstallString, app.QuietUninstallString })
        {
            if (string.IsNullOrWhiteSpace(src)) continue;
            foreach (Match m in guidRegex.Matches(src))
            {
                if (guids.Add(m.Value))
                {
                    var packed = UninstallerDetector.ToMsiPackedGuid(m.Value);
                    if (!string.IsNullOrEmpty(packed))
                    {
                        packedGuids.Add(packed);
                    }
                }
            }
        }

        var exeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddExeFromCommand(app.DisplayIcon, exeNames);
        AddExeFromCommand(app.UninstallString, exeNames);
        AddExeFromCommand(app.QuietUninstallString, exeNames);

        if (!string.IsNullOrWhiteSpace(installLoc) && Directory.Exists(installLoc))
        {
            try
            {
                foreach (var exe in Directory.EnumerateFiles(installLoc, "*.exe", SearchOption.TopDirectoryOnly).Take(12))
                {
                    var fileName = Path.GetFileName(exe);
                    var baseName = Path.GetFileNameWithoutExtension(exe);
                    if (!GenericExeNames.Contains(baseName) && baseName.Length >= 4)
                    {
                        exeNames.Add(fileName);
                    }
                }
            }
            catch { }
        }

        return new AppSearchProfile
        {
            PrimaryName = primaryName,
            NameVariants = nameVariants,
            Publisher = publisher,
            InstallLocation = installLoc,
            InstallFolderName = installFolderName,
            Guids = guids.ToList(),
            PackedGuids = packedGuids.ToList(),
            ExecutableNames = exeNames.ToList()
        };
    }

    private static void AddExeFromCommand(string? raw, HashSet<string> exeNames)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var parsed = UninstallerDetector.ParseCommandLine(raw);
        var candidate = parsed?.Executable;
        if (string.IsNullOrWhiteSpace(candidate)) return;

        var fileName = Path.GetFileName(candidate);
        var baseName = Path.GetFileNameWithoutExtension(candidate);
        if (!string.IsNullOrWhiteSpace(fileName) &&
            fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            !GenericExeNames.Contains(baseName) &&
            baseName.Length >= 4)
        {
            exeNames.Add(fileName);
        }
    }

    private static void ScanFileSystemRoots(AppSearchProfile profile, List<LeftoverItem> results, CancellationToken cancellationToken)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localLow = !string.IsNullOrEmpty(userProfile) ? Path.Combine(userProfile, "AppData", "LocalLow") : string.Empty;
        var localPrograms = !string.IsNullOrEmpty(localAppData) ? Path.Combine(localAppData, "Programs") : string.Empty;

        var roots = new (string Path, string Label)[]
        {
            (roamingAppData, "Dados de usuário (AppData\\Roaming)"),
            (localAppData, "Dados/cache local (AppData\\Local)"),
            (localLow, "Dados locais (AppData\\LocalLow)"),
            (localPrograms, "Instalação por usuário (Local\\Programs)"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Dados compartilhados (ProgramData)"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Arquivos de Programas"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Arquivos de Programas (x86)"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "Arquivos Comuns"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86), "Arquivos Comuns (x86)")
        };

        foreach (var (root, label) in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            FindMatchingFolders(root, label, profile, results, cancellationToken);
        }
    }

    private static void FindMatchingFolders(
        string root,
        string locationLabel,
        AppSearchProfile profile,
        List<LeftoverItem> results,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsProtectedSystemPath(dir)) continue;

                var dirName = Path.GetFileName(dir);
                if (string.IsNullOrWhiteSpace(dirName)) continue;

                // Verifica sempre dentro de pastas do fabricante (mesmo se o fabricante for conhecido/compartilhado)
                if (!string.IsNullOrWhiteSpace(profile.Publisher) &&
                    dirName.Equals(profile.Publisher, StringComparison.OrdinalIgnoreCase))
                {
                    ScanInsidePublisherFolder(dir, locationLabel, profile, results, cancellationToken);
                    continue;
                }

                if (BlacklistedNames.Contains(dirName))
                    continue;

                var match = MatchFolderName(dirName, profile);
                if (match.IsMatch)
                {
                    results.Add(new LeftoverItem
                    {
                        Path = dir,
                        ItemType = LeftoverType.Directory,
                        Safety = match.Safety,
                        IsSelected = match.Safety == SafetyLevel.Safe,
                        Description = $"Pasta residual em {locationLabel}",
                        SizeBytes = CalculateDirectorySize(dir)
                    });
                }
            }
        }
        catch { }
    }

    private static void ScanInsidePublisherFolder(
        string publisherDir,
        string locationLabel,
        AppSearchProfile profile,
        List<LeftoverItem> results,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(publisherDir))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsProtectedSystemPath(sub)) continue;

                var subName = Path.GetFileName(sub);
                if (string.IsNullOrWhiteSpace(subName) || BlacklistedNames.Contains(subName)) continue;

                var match = MatchFolderName(subName, profile);
                if (match.IsMatch)
                {
                    results.Add(new LeftoverItem
                    {
                        Path = sub,
                        ItemType = LeftoverType.Directory,
                        Safety = SafetyLevel.Safe,
                        IsSelected = true,
                        Description = $"Pasta residual do aplicativo do fabricante em {locationLabel}",
                        SizeBytes = CalculateDirectorySize(sub)
                    });
                }
            }
        }
        catch { }
    }

    private static (bool IsMatch, SafetyLevel Safety) MatchFolderName(string dirName, AppSearchProfile profile)
    {
        foreach (var variant in profile.NameVariants)
        {
            if (dirName.Equals(variant, StringComparison.OrdinalIgnoreCase))
                return (true, SafetyLevel.Safe);
        }

        foreach (var guid in profile.Guids)
        {
            if (dirName.Equals(guid, StringComparison.OrdinalIgnoreCase))
                return (true, SafetyLevel.Safe);
        }

        foreach (var variant in profile.NameVariants)
        {
            if (variant.Length >= 5 &&
                dirName.Contains(variant, StringComparison.OrdinalIgnoreCase) &&
                dirName.Length <= variant.Length + 8)
            {
                return (true, SafetyLevel.Safe);
            }
        }

        return (false, SafetyLevel.Medium);
    }

    private static void ScanInstallerCaches(AppSearchProfile profile, List<LeftoverItem> results, CancellationToken cancellationToken)
    {
        if (profile.Guids.Count == 0) return;

        var installShieldBases = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "InstallShield Installation Information"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "InstallShield Installation Information")
        };

        foreach (var baseDir in installShieldBases.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)))
        {
            foreach (var guid in profile.Guids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Path.Combine(baseDir, guid);
                if (Directory.Exists(target))
                {
                    results.Add(new LeftoverItem
                    {
                        Path = target,
                        ItemType = LeftoverType.Directory,
                        Safety = SafetyLevel.Safe,
                        Description = "Cache residual do instalador InstallShield",
                        SizeBytes = CalculateDirectorySize(target)
                    });
                }
            }
        }

        var packageCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Package Cache");
        if (Directory.Exists(packageCache))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(packageCache))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(dir);
                    if (profile.Guids.Any(g => name.StartsWith(g, StringComparison.OrdinalIgnoreCase)))
                    {
                        results.Add(new LeftoverItem
                        {
                            Path = dir,
                            ItemType = LeftoverType.Directory,
                            Safety = SafetyLevel.Safe,
                            Description = "Cache residual de pacotes do instalador (Package Cache)",
                            SizeBytes = CalculateDirectorySize(dir)
                        });
                    }
                }
            }
            catch { }
        }
    }

    private static void ScanShortcuts(AppSearchProfile profile, List<LeftoverItem> results, CancellationToken cancellationToken)
    {
        var shortcutRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")
        };

        foreach (var root in shortcutRoots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r)))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Pastas no Menu Iniciar
            if (root.EndsWith("Programs", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(root))
                    {
                        var dirName = Path.GetFileName(dir);
                        if (BlacklistedNames.Contains(dirName)) continue;

                        if (MatchFolderName(dirName, profile).IsMatch || DirectoryShortcutsPointToApp(dir, profile))
                        {
                            results.Add(new LeftoverItem
                            {
                                Path = dir,
                                ItemType = LeftoverType.Directory,
                                Safety = SafetyLevel.Safe,
                                Description = "Pasta de atalhos residual no Menu Iniciar",
                                SizeBytes = CalculateDirectorySize(dir)
                            });
                        }
                    }
                }
                catch { }
            }

            // Atalhos .lnk / .url na raiz ou em subpastas de 1 nível
            ScanShortcutFilesInDir(root, profile, results, depth: 0, cancellationToken);
        }
    }

    private static void ScanShortcutFilesInDir(
        string dir,
        AppSearchProfile profile,
        List<LeftoverItem> results,
        int depth,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) &&
                    !file.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var baseName = Path.GetFileNameWithoutExtension(file);
                var matchesByTarget = ShortcutReferencesApp(file, profile);
                var matchesByExactName = !BlacklistedNames.Contains(baseName) &&
                                         profile.NameVariants.Any(v => baseName.Equals(v, StringComparison.OrdinalIgnoreCase));

                if (matchesByTarget || matchesByExactName)
                {
                    results.Add(new LeftoverItem
                    {
                        Path = file,
                        ItemType = LeftoverType.File,
                        Safety = SafetyLevel.Safe,
                        Description = "Atalho residual do programa",
                        SizeBytes = SafeFileLength(file)
                    });
                }
            }

            if (depth == 0 && dir.EndsWith("Programs", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    ScanShortcutFilesInDir(sub, profile, results, depth + 1, cancellationToken);
                }
            }
        }
        catch { }
    }

    private static bool DirectoryShortcutsPointToApp(string dir, AppSearchProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.InstallLocation)) return false;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories).Take(10))
            {
                if (ShortcutReferencesApp(file, profile)) return true;
            }
        }
        catch { }
        return false;
    }

    private static bool ShortcutReferencesApp(string shortcutFile, AppSearchProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.InstallLocation) && profile.ExecutableNames.Count == 0)
            return false;

        try
        {
            var bytes = File.ReadAllBytes(shortcutFile);
            if (bytes.Length == 0 || bytes.Length > 64 * 1024) return false;

            if (!string.IsNullOrWhiteSpace(profile.InstallLocation) &&
                ContainsAsciiOrUtf16IgnoreCase(bytes, profile.InstallLocation))
            {
                return true;
            }

            foreach (var exe in profile.ExecutableNames)
            {
                if (ContainsAsciiOrUtf16IgnoreCase(bytes, "\\" + exe))
                {
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    private static void ScanTempAndPrefetch(AppSearchProfile profile, List<LeftoverItem> results, CancellationToken cancellationToken)
    {
        var tempRoot = Path.GetTempPath();
        if (!string.IsNullOrWhiteSpace(tempRoot) && Directory.Exists(tempRoot))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(tempRoot))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(dir);
                    if (BlacklistedNames.Contains(name)) continue;

                    var guidMatch = profile.Guids.Any(g => name.Contains(g, StringComparison.OrdinalIgnoreCase));
                    var exactNameMatch = profile.NameVariants.Any(v => v.Length >= 5 && name.Equals(v, StringComparison.OrdinalIgnoreCase));

                    if (guidMatch || exactNameMatch)
                    {
                        results.Add(new LeftoverItem
                        {
                            Path = dir,
                            ItemType = LeftoverType.Directory,
                            Safety = SafetyLevel.Medium,
                            IsSelected = guidMatch,
                            Description = "Pasta temporária residual do aplicativo",
                            SizeBytes = CalculateDirectorySize(dir)
                        });
                    }
                }
            }
            catch { }
        }

        var prefetchDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
        if (Directory.Exists(prefetchDir) && profile.ExecutableNames.Count > 0)
        {
            try
            {
                foreach (var exe in profile.ExecutableNames)
                {
                    var exeUpper = exe.ToUpperInvariant();
                    foreach (var pf in Directory.EnumerateFiles(prefetchDir, $"{exeUpper}-*.pf"))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        results.Add(new LeftoverItem
                        {
                            Path = pf,
                            ItemType = LeftoverType.File,
                            Safety = SafetyLevel.Safe,
                            Description = "Arquivo de cache Prefetch do Windows",
                            SizeBytes = SafeFileLength(pf)
                        });
                    }
                }
            }
            catch { }
        }
    }

    private static void ScanRegistryLeftovers(
        InstalledApp app,
        AppSearchProfile profile,
        List<LeftoverItem> results,
        CancellationToken cancellationToken)
    {
        var views = Environment.Is64BitOperatingSystem
            ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
            : new[] { RegistryView.Default };

        // 1. Chave principal de Uninstall do aplicativo (respeitando LocalMachine/CurrentUser e RegistryView)
        if (!string.IsNullOrWhiteSpace(app.RegistryKeyPath))
        {
            var preferredView = app.Is64Bit ? RegistryView.Registry64 : RegistryView.Registry32;
            CheckUninstallRegistryKey(app.RegistryKeyPath, preferredView, results);
        }

        // 2. Outras entradas de Uninstall órfãs correspondentes por GUID ou DisplayName exato
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ScanMatchingUninstallKeys(hive, view, app.DisplayName, profile, results);
            }
        }

        // 3. Software\<AppName> e Software\<Publisher>\<AppName> em ambas visões
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CheckSoftwareKeys(hive, view, profile, results);
            }
        }

        // 4. Windows Installer Packed GUIDs (MSI Products / Features / UserData)
        if (profile.PackedGuids.Count > 0)
        {
            foreach (var packed in profile.PackedGuids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CheckExactRegistryKey(RegistryHive.LocalMachine, RegistryView.Registry64, $@"SOFTWARE\Classes\Installer\Products\{packed}", "Registro residual do produto Windows Installer (MSI)", results);
                CheckExactRegistryKey(RegistryHive.CurrentUser, RegistryView.Registry64, $@"SOFTWARE\Classes\Installer\Products\{packed}", "Registro residual do produto Windows Installer (MSI)", results);
                CheckExactRegistryKey(RegistryHive.LocalMachine, RegistryView.Registry64, $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData\S-1-5-18\Products\{packed}", "Metadados residuais do Windows Installer (MSI)", results);
                CheckExactRegistryKey(RegistryHive.LocalMachine, RegistryView.Registry64, $@"SOFTWARE\Classes\Installer\Features\{packed}", "Recursos residuais do Windows Installer (MSI)", results);
            }
        }

        // 5. Inicialização Automática (Run / RunOnce)
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in views)
            {
                foreach (var runPath in new[] { @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\RunOnce" })
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ScanRegistryValuesForAppReference(hive, view, runPath, profile, "Entrada residual de inicialização automática (Startup)", SafetyLevel.Safe, results);
                }
            }
        }

        // 6. App Paths
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ScanAppPaths(hive, view, profile, results);
            }
        }

        // 7. Serviços do Windows apontando para a pasta de instalação
        ScanServicesForInstallLocation(profile, results, cancellationToken);

        // 8. Classes / Associações de Aplicativos (apenas quando o comando referencia a pasta de instalação)
        ScanApplicationClasses(profile, views, results, cancellationToken);

        // 9. MUICache, AppCompatFlags, SharedDLLs e Tracing
        ScanSystemHistoryAndSharedDlls(profile, views, results, cancellationToken);
    }

    private static void CheckUninstallRegistryKey(string fullKeyPath, RegistryView preferredView, List<LeftoverItem> results)
    {
        if (!TryParseRegistryPath(fullKeyPath, out var hive, out var subKeyPath)) return;

        var viewToUse = FindExistingViewForKey(hive, subKeyPath, preferredView);
        if (viewToUse == null) return;

        results.Add(new LeftoverItem
        {
            Path = FormatDisplayRegistryPath(hive, viewToUse.Value, subKeyPath),
            RegistryKeyPath = $@"{hive}\{subKeyPath}",
            RegistryView = viewToUse.Value,
            ItemType = LeftoverType.RegistryKey,
            Safety = SafetyLevel.Safe,
            Description = "Entrada residual de desinstalação no Registro do Windows"
        });
    }

    private static void ScanMatchingUninstallKeys(
        RegistryHive hive,
        RegistryView view,
        string displayName,
        AppSearchProfile profile,
        List<LeftoverItem> results)
    {
        const string uninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstallKey = baseKey.OpenSubKey(uninstallSubKey);
            if (uninstallKey == null) return;

            foreach (var keyName in uninstallKey.GetSubKeyNames())
            {
                var matchesGuid = profile.Guids.Any(g => keyName.Equals(g, StringComparison.OrdinalIgnoreCase));
                var matchesName = false;

                if (!matchesGuid)
                {
                    try
                    {
                        using var sub = uninstallKey.OpenSubKey(keyName);
                        var dn = sub?.GetValue("DisplayName")?.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(dn) && dn.Equals(displayName, StringComparison.OrdinalIgnoreCase))
                        {
                            matchesName = true;
                        }
                    }
                    catch { }
                }

                if (matchesGuid || matchesName)
                {
                    var fullSubPath = $@"{uninstallSubKey}\{keyName}";
                    results.Add(new LeftoverItem
                    {
                        Path = FormatDisplayRegistryPath(hive, view, fullSubPath),
                        RegistryKeyPath = $@"{hive}\{fullSubPath}",
                        RegistryView = view,
                        ItemType = LeftoverType.RegistryKey,
                        Safety = SafetyLevel.Safe,
                        Description = "Entrada residual de desinstalação no Registro do Windows"
                    });
                }
            }
        }
        catch { }
    }

    private static void CheckSoftwareKeys(
        RegistryHive hive,
        RegistryView view,
        AppSearchProfile profile,
        List<LeftoverItem> results)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var softwareKey = baseKey.OpenSubKey("Software");
            if (softwareKey == null) return;

            foreach (var keyName in softwareKey.GetSubKeyNames())
            {
                if (BlacklistedNames.Contains(keyName)) continue;

                if (profile.NameVariants.Any(v => keyName.Equals(v, StringComparison.OrdinalIgnoreCase)))
                {
                    var subPath = $@"Software\{keyName}";
                    results.Add(new LeftoverItem
                    {
                        Path = FormatDisplayRegistryPath(hive, view, subPath),
                        RegistryKeyPath = $@"{hive}\{subPath}",
                        RegistryView = view,
                        ItemType = LeftoverType.RegistryKey,
                        Safety = SafetyLevel.Safe,
                        Description = "Chave de configuração residual no Registro"
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(profile.Publisher))
            {
                var pubSubPath = $@"Software\{profile.Publisher}";
                using var pubKey = baseKey.OpenSubKey(pubSubPath);
                if (pubKey != null)
                {
                    foreach (var keyName in pubKey.GetSubKeyNames())
                    {
                        if (BlacklistedNames.Contains(keyName)) continue;
                        if (profile.NameVariants.Any(v => keyName.Equals(v, StringComparison.OrdinalIgnoreCase) ||
                                                          (v.Length >= 5 && keyName.Contains(v, StringComparison.OrdinalIgnoreCase) && keyName.Length <= v.Length + 8)))
                        {
                            var fullSub = $@"{pubSubPath}\{keyName}";
                            results.Add(new LeftoverItem
                            {
                                Path = FormatDisplayRegistryPath(hive, view, fullSub),
                                RegistryKeyPath = $@"{hive}\{fullSub}",
                                RegistryView = view,
                                ItemType = LeftoverType.RegistryKey,
                                Safety = SafetyLevel.Safe,
                                Description = "Subchave de registro residual do fabricante/aplicativo"
                            });
                        }
                    }
                }
            }
        }
        catch { }
    }

    private static void CheckExactRegistryKey(
        RegistryHive hive,
        RegistryView view,
        string subPath,
        string description,
        List<LeftoverItem> results)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(subPath);
            if (key != null)
            {
                results.Add(new LeftoverItem
                {
                    Path = FormatDisplayRegistryPath(hive, view, subPath),
                    RegistryKeyPath = $@"{hive}\{subPath}",
                    RegistryView = view,
                    ItemType = LeftoverType.RegistryKey,
                    Safety = SafetyLevel.Safe,
                    Description = description
                });
            }
        }
        catch { }
    }

    private static void ScanRegistryValuesForAppReference(
        RegistryHive hive,
        RegistryView view,
        string subPath,
        AppSearchProfile profile,
        string description,
        SafetyLevel safety,
        List<LeftoverItem> results)
    {
        if (string.IsNullOrWhiteSpace(profile.InstallLocation) && profile.ExecutableNames.Count == 0)
            return;

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(subPath);
            if (key == null) return;

            foreach (var valName in key.GetValueNames())
            {
                var valData = key.GetValue(valName)?.ToString();
                var matchByInstallLoc = !string.IsNullOrWhiteSpace(profile.InstallLocation) &&
                                        ((valData?.Contains(profile.InstallLocation, StringComparison.OrdinalIgnoreCase) ?? false) ||
                                         valName.Contains(profile.InstallLocation, StringComparison.OrdinalIgnoreCase));

                var matchByExe = !string.IsNullOrWhiteSpace(valData) &&
                                 profile.ExecutableNames.Any(exe => valData.Contains("\\" + exe, StringComparison.OrdinalIgnoreCase));

                if (matchByInstallLoc || matchByExe)
                {
                    var displayKey = FormatDisplayRegistryPath(hive, view, subPath);
                    results.Add(new LeftoverItem
                    {
                        Path = string.IsNullOrEmpty(valName) ? displayKey : $@"{displayKey} [{valName}]",
                        RegistryKeyPath = $@"{hive}\{subPath}",
                        ValueName = valName,
                        RegistryView = view,
                        ItemType = LeftoverType.RegistryValue,
                        Safety = safety,
                        Description = description
                    });
                }
            }
        }
        catch { }
    }

    private static void ScanAppPaths(RegistryHive hive, RegistryView view, AppSearchProfile profile, List<LeftoverItem> results)
    {
        if (string.IsNullOrWhiteSpace(profile.InstallLocation)) return;
        const string appPathsSubKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths";

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(appPathsSubKey);
            if (root == null) return;

            foreach (var keyName in root.GetSubKeyNames())
            {
                try
                {
                    using var sub = root.OpenSubKey(keyName);
                    if (sub == null) continue;
                    var defVal = sub.GetValue(null)?.ToString() ?? string.Empty;
                    var pathVal = sub.GetValue("Path")?.ToString() ?? string.Empty;

                    if (defVal.Contains(profile.InstallLocation, StringComparison.OrdinalIgnoreCase) ||
                        pathVal.Contains(profile.InstallLocation, StringComparison.OrdinalIgnoreCase))
                    {
                        var fullSub = $@"{appPathsSubKey}\{keyName}";
                        results.Add(new LeftoverItem
                        {
                            Path = FormatDisplayRegistryPath(hive, view, fullSub),
                            RegistryKeyPath = $@"{hive}\{fullSub}",
                            RegistryView = view,
                            ItemType = LeftoverType.RegistryKey,
                            Safety = SafetyLevel.Safe,
                            Description = "Registro residual de caminho do executável (App Paths)"
                        });
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private static void ScanServicesForInstallLocation(AppSearchProfile profile, List<LeftoverItem> results, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(profile.InstallLocation)) return;
        const string servicesPath = @"SYSTEM\CurrentControlSet\Services";

        try
        {
            using var lm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var servicesKey = lm.OpenSubKey(servicesPath);
            if (servicesKey == null) return;

            foreach (var svcName in servicesKey.GetSubKeyNames())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var svc = servicesKey.OpenSubKey(svcName);
                    var imagePath = svc?.GetValue("ImagePath")?.ToString();
                    if (!string.IsNullOrWhiteSpace(imagePath) &&
                        imagePath.Contains(profile.InstallLocation, StringComparison.OrdinalIgnoreCase))
                    {
                        var fullSub = $@"{servicesPath}\{svcName}";
                        results.Add(new LeftoverItem
                        {
                            Path = FormatDisplayRegistryPath(RegistryHive.LocalMachine, RegistryView.Registry64, fullSub),
                            RegistryKeyPath = $@"LocalMachine\{fullSub}",
                            RegistryView = RegistryView.Registry64,
                            ItemType = LeftoverType.RegistryKey,
                            Safety = SafetyLevel.Medium,
                            IsSelected = true,
                            Description = "Entrada residual de serviço do Windows vinculada à pasta removida"
                        });
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private static void ScanApplicationClasses(AppSearchProfile profile, RegistryView[] views, List<LeftoverItem> results, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(profile.InstallLocation)) return;

        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var appsKey = baseKey.OpenSubKey(@"Software\Classes\Applications");
                    if (appsKey == null) continue;

                    foreach (var exeKeyName in appsKey.GetSubKeyNames())
                    {
                        if (!profile.ExecutableNames.Contains(exeKeyName, StringComparer.OrdinalIgnoreCase))
                            continue;

                        using var cmdKey = appsKey.OpenSubKey($@"{exeKeyName}\shell\open\command");
                        var cmdVal = cmdKey?.GetValue(null)?.ToString();
                        if (!string.IsNullOrWhiteSpace(cmdVal) &&
                            cmdVal.Contains(profile.InstallLocation, StringComparison.OrdinalIgnoreCase))
                        {
                            var fullSub = $@"Software\Classes\Applications\{exeKeyName}";
                            results.Add(new LeftoverItem
                            {
                                Path = FormatDisplayRegistryPath(hive, view, fullSub),
                                RegistryKeyPath = $@"{hive}\{fullSub}",
                                RegistryView = view,
                                ItemType = LeftoverType.RegistryKey,
                                Safety = SafetyLevel.Safe,
                                Description = "Associação residual de aplicativo no menu Abrir Com"
                            });
                        }
                    }
                }
                catch { }
            }
        }
    }

    private static void ScanSystemHistoryAndSharedDlls(AppSearchProfile profile, RegistryView[] views, List<LeftoverItem> results, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(profile.InstallLocation))
        {
            ScanRegistryValuesForAppReference(
                RegistryHive.CurrentUser,
                RegistryView.Registry64,
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache",
                profile,
                "Entrada residual no cache de nomes do Windows (MUICache)",
                SafetyLevel.Safe,
                results);

            ScanRegistryValuesForAppReference(
                RegistryHive.CurrentUser,
                RegistryView.Registry64,
                @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store",
                profile,
                "Entrada residual no Assistente de Compatibilidade",
                SafetyLevel.Safe,
                results);

            ScanRegistryValuesForAppReference(
                RegistryHive.CurrentUser,
                RegistryView.Registry64,
                @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers",
                profile,
                "Configuração residual de compatibilidade",
                SafetyLevel.Safe,
                results);

            foreach (var view in views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ScanRegistryValuesForAppReference(
                    RegistryHive.LocalMachine,
                    view,
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs",
                    profile,
                    "Referência residual de DLL compartilhada apontando para pasta removida",
                    SafetyLevel.Safe,
                    results);
            }
        }

        // Tracing logs
        foreach (var exe in profile.ExecutableNames)
        {
            var baseExe = Path.GetFileNameWithoutExtension(exe);
            if (baseExe.Length < 5) continue;

            foreach (var suffix in new[] { "_RASAPI32", "_RASMANCS" })
            {
                CheckExactRegistryKey(
                    RegistryHive.LocalMachine,
                    RegistryView.Registry64,
                    $@"SOFTWARE\Microsoft\Tracing\{baseExe}{suffix}",
                    "Chave residual de diagnóstico/tracing do Windows",
                    results);
            }
        }
    }

    private static IReadOnlyList<LeftoverItem> ScanAppxLeftovers(InstalledApp app, CancellationToken cancellationToken)
    {
        var results = new List<LeftoverItem>();
        if (string.IsNullOrWhiteSpace(app.PackageFullName)) return results;

        var parts = app.PackageFullName.Split('_');
        if (parts.Length < 2) return results;

        var packageName = parts[0];
        var publisherId = parts[^1];
        var familyName = $"{packageName}_{publisherId}";

        var packagesDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        if (Directory.Exists(packagesDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var targetDir = Path.Combine(packagesDir, familyName);
            if (Directory.Exists(targetDir) && !IsProtectedSystemPath(targetDir))
            {
                results.Add(new LeftoverItem
                {
                    Path = targetDir,
                    ItemType = LeftoverType.Directory,
                    Safety = SafetyLevel.Safe,
                    Description = "Pasta de dados locais residual do aplicativo da Loja (UWP)",
                    SizeBytes = CalculateDirectorySize(targetDir)
                });
            }
        }

        return results;
    }

    public static bool RegistryKeyExists(string fullPath, RegistryView? preferredView = null)
    {
        if (!TryParseRegistryPath(fullPath, out var hive, out var subKeyPath))
            return false;

        return FindExistingViewForKey(hive, subKeyPath, preferredView) != null;
    }

    public static bool DeleteUninstallEntry(InstalledApp app)
    {
        if (string.IsNullOrWhiteSpace(app.RegistryKeyPath)) return false;
        var preferredView = app.Is64Bit ? RegistryView.Registry64 : RegistryView.Registry32;
        var item = new LeftoverItem
        {
            Path = app.RegistryKeyPath,
            RegistryKeyPath = app.RegistryKeyPath,
            RegistryView = preferredView,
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
                if (IsProtectedSystemPath(item.Path))
                {
                    error = "Caminho protegido do sistema não pode ser excluído.";
                    return false;
                }

                if (Directory.Exists(item.Path))
                {
                    DeleteDirectoryForcefully(item.Path);
                }
                return true;
            }

            if (item.ItemType == LeftoverType.File)
            {
                if (IsProtectedSystemPath(item.Path))
                {
                    error = "Arquivo protegido do sistema não pode ser excluído.";
                    return false;
                }

                if (File.Exists(item.Path))
                {
                    DeleteFileForcefully(item.Path);
                }
                return true;
            }

            if (item.ItemType == LeftoverType.RegistryKey)
            {
                var keyPath = item.RegistryKeyPath ?? item.Path;
                return DeleteRegistryKeyByPath(keyPath, item.RegistryView);
            }

            if (item.ItemType == LeftoverType.RegistryValue)
            {
                var keyPath = item.RegistryKeyPath ?? item.Path;
                return DeleteRegistryValueByPath(keyPath, item.ValueName ?? string.Empty, item.RegistryView);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void DeleteDirectoryForcefully(string path)
    {
        ClearReadOnlyAttributes(path);
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Thread.Sleep(250);
            ClearReadOnlyAttributes(path);
            Directory.Delete(path, recursive: true);
        }
    }

    private static void DeleteFileForcefully(string path)
    {
        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            Thread.Sleep(250);
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    private static void ClearReadOnlyAttributes(string rootDir)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
            foreach (var dir in Directory.EnumerateDirectories(rootDir, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(dir, FileAttributes.Normal); } catch { }
            }
            try { File.SetAttributes(rootDir, FileAttributes.Normal); } catch { }
        }
        catch { }
    }

    private static bool DeleteRegistryKeyByPath(string fullPath, RegistryView? preferredView)
    {
        if (!TryParseRegistryPath(fullPath, out var hive, out var subPath))
            return false;

        var lastSlash = subPath.LastIndexOf('\\');
        if (lastSlash < 0) return false;

        var parentPath = subPath[..lastSlash];
        var subKeyName = subPath[(lastSlash + 1)..];

        var viewToUse = FindExistingViewForKey(hive, subPath, preferredView);
        if (viewToUse == null)
        {
            // Se a chave já não existe, considera limpa
            return true;
        }

        using var baseKey = RegistryKey.OpenBaseKey(hive, viewToUse.Value);
        using var parentKey = baseKey.OpenSubKey(parentPath, writable: true);
        if (parentKey == null) return false;

        parentKey.DeleteSubKeyTree(subKeyName, throwOnMissingSubKey: false);
        return true;
    }

    private static bool DeleteRegistryValueByPath(string fullKeyPath, string valueName, RegistryView? preferredView)
    {
        if (!TryParseRegistryPath(fullKeyPath, out var hive, out var subPath))
            return false;

        var viewToUse = FindExistingViewForKey(hive, subPath, preferredView);
        if (viewToUse == null)
            return true;

        using var baseKey = RegistryKey.OpenBaseKey(hive, viewToUse.Value);
        using var key = baseKey.OpenSubKey(subPath, writable: true);
        if (key == null) return false;

        key.DeleteValue(valueName, throwOnMissingValue: false);
        return true;
    }

    private static RegistryView? FindExistingViewForKey(RegistryHive hive, string subKeyPath, RegistryView? preferredView)
    {
        var views = new List<RegistryView>();
        if (preferredView.HasValue)
            views.Add(preferredView.Value);

        if (Environment.Is64BitOperatingSystem)
        {
            if (!views.Contains(RegistryView.Registry64)) views.Add(RegistryView.Registry64);
            if (!views.Contains(RegistryView.Registry32)) views.Add(RegistryView.Registry32);
        }
        else if (!views.Contains(RegistryView.Default))
        {
            views.Add(RegistryView.Default);
        }

        foreach (var view in views)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var key = baseKey.OpenSubKey(subKeyPath);
                if (key != null) return view;
            }
            catch { }
        }

        return null;
    }

    private static bool TryParseRegistryPath(string fullPath, out RegistryHive hive, out string subKeyPath)
    {
        hive = RegistryHive.LocalMachine;
        subKeyPath = string.Empty;

        if (string.IsNullOrWhiteSpace(fullPath)) return false;

        var parts = fullPath.Split('\\', 2);
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1])) return false;

        subKeyPath = parts[1];

        switch (parts[0].Trim().ToUpperInvariant())
        {
            case "HKEY_LOCAL_MACHINE":
            case "HKLM":
            case "LOCALMACHINE":
                hive = RegistryHive.LocalMachine;
                return true;

            case "HKEY_CURRENT_USER":
            case "HKCU":
            case "CURRENTUSER":
                hive = RegistryHive.CurrentUser;
                return true;

            case "HKEY_CLASSES_ROOT":
            case "HKCR":
            case "CLASSESROOT":
                hive = RegistryHive.ClassesRoot;
                return true;

            default:
                return false;
        }
    }

    private static string FormatDisplayRegistryPath(RegistryHive hive, RegistryView view, string subPath)
    {
        var hiveName = hive switch
        {
            RegistryHive.LocalMachine => "HKEY_LOCAL_MACHINE",
            RegistryHive.CurrentUser => "HKEY_CURRENT_USER",
            RegistryHive.ClassesRoot => "HKEY_CLASSES_ROOT",
            _ => hive.ToString()
        };

        if (Environment.Is64BitOperatingSystem &&
            view == RegistryView.Registry32 &&
            subPath.StartsWith(@"Software\", StringComparison.OrdinalIgnoreCase) &&
            !subPath.StartsWith(@"Software\Wow6432Node\", StringComparison.OrdinalIgnoreCase))
        {
            return $@"{hiveName}\Software\Wow6432Node\{subPath["Software\\".Length..]}";
        }

        return $@"{hiveName}\{subPath}";
    }

    private static IReadOnlyList<LeftoverItem> DeduplicateAndSort(List<LeftoverItem> raw)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unique = new List<LeftoverItem>();

        foreach (var item in raw)
        {
            var key = item.ItemType switch
            {
                LeftoverType.RegistryValue => $"REGVAL|{item.RegistryKeyPath}|{item.ValueName}|{item.RegistryView}",
                LeftoverType.RegistryKey => $"REGKEY|{item.RegistryKeyPath ?? item.Path}|{item.RegistryView}",
                _ => $"FS|{item.ItemType}|{item.Path.TrimEnd('\\')}"
            };

            if (seen.Add(key))
            {
                unique.Add(item);
            }
        }

        // Remove arquivos/subpastas de sistema de arquivos cujo diretório pai já foi incluído
        var dirPaths = unique
            .Where(i => i.ItemType == LeftoverType.Directory)
            .Select(i => i.Path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)
            .ToList();

        var filtered = unique.Where(item =>
        {
            if (item.ItemType != LeftoverType.Directory && item.ItemType != LeftoverType.File)
                return true;

            var normalized = item.Path.TrimEnd(Path.DirectorySeparatorChar);
            return !dirPaths.Any(parent =>
                normalized.Length > parent.Length &&
                normalized.StartsWith(parent, StringComparison.OrdinalIgnoreCase));
        });

        return filtered
            .OrderBy(i => i.Safety)
            .ThenBy(i => i.ItemType)
            .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string SanitizeSearchName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var name = Regex.Replace(raw, @"\s*(v?\d+(\.\d+)+|64-bit|32-bit|\(x86\)|\(x64\)|\(64-bit\)|\(32-bit\))\s*$", "", RegexOptions.IgnoreCase);
        return name.Trim();
    }

    private static string SanitizePublisher(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var clean = Regex.Replace(raw, @",?\s*(Inc\.?|LLC|Ltd\.?|Corp\.?|Corporation|GmbH|S\.A\.|s\.r\.o\.|B\.V\.|Co\.?)\s*$", "", RegexOptions.IgnoreCase).Trim();
        if (BlacklistedNames.Contains(clean) || clean.Length < 3) return string.Empty;
        return clean;
    }

    public static bool IsProtectedSystemPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;

        string full;
        try
        {
            full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return true;
        }

        // Raiz de unidade (ex: C:)
        if (full.Length <= 3 && full.EndsWith(':')) return true;

        var protectedPaths = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Package Cache"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "InstallShield Installation Information"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "InstallShield Installation Information")
        };

        foreach (var p in protectedPaths)
        {
            if (!string.IsNullOrWhiteSpace(p) &&
                full.Equals(p.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Nunca apagar a biblioteca de jogos da Steam
        if (full.EndsWith(@"\Steam\steamapps", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool ContainsAsciiOrUtf16IgnoreCase(byte[] data, string needle)
    {
        if (string.IsNullOrEmpty(needle)) return false;

        var ascii = Encoding.ASCII.GetString(data);
        if (ascii.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;

        var utf16 = Encoding.Unicode.GetString(data);
        return utf16.Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<LeftoverItem> ScanBrowserExtensionLeftovers(InstalledApp app, CancellationToken cancellationToken)
    {
        var results = new List<LeftoverItem>();

        BrowserExtensionRemovalService.ExtractExtensionDetails(
            app,
            out _,
            out var profileDirectory,
            out var extensionId,
            out var extensionDirectory,
            out _);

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
                    SizeBytes = SafeFileLength(app.InstallLocation)
                });
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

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

        if (!string.IsNullOrWhiteSpace(extensionId))
        {
            var registryPaths = new[]
            {
                (@"HKEY_CURRENT_USER\Software\Google\Chrome\Extensions", RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Google\Chrome\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\Google\Chrome\Extensions", RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Google\Chrome\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\WOW6432Node\Google\Chrome\Extensions", RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Google\Chrome\Extensions"),
                (@"HKEY_CURRENT_USER\Software\Microsoft\Edge\Extensions", RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Edge\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\Microsoft\Edge\Extensions", RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Edge\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\WOW6432Node\Microsoft\Edge\Extensions", RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Edge\Extensions"),
                (@"HKEY_CURRENT_USER\Software\BraveSoftware\Brave\Extensions", RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\BraveSoftware\Brave\Extensions"),
                (@"HKEY_LOCAL_MACHINE\Software\BraveSoftware\Brave\Extensions", RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\BraveSoftware\Brave\Extensions")
            };

            foreach (var (fullPrefix, hive, view, subKey) in registryPaths)
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var key = baseKey.OpenSubKey($@"{subKey}\{extensionId}");
                    if (key != null)
                    {
                        results.Add(new LeftoverItem
                        {
                            Path = $@"{fullPrefix}\{extensionId}",
                            RegistryKeyPath = $@"{hive}\{subKey}\{extensionId}",
                            RegistryView = view,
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

    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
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
