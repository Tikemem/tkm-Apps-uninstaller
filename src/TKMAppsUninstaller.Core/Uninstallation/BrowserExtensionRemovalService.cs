using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Uninstallation;

public sealed class BrowserExtensionRemovalService
{
    public async Task<UninstallResult> RemoveAsync(InstalledApp app, CancellationToken cancellationToken = default)
    {
        var location = app.InstallLocation;
        var browserName = app.Publisher ?? string.Empty;

        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                // 1. Fechar o navegador para evitar que o processo em memória (ou em segundo plano)
                // recrie os arquivos, restaure o Preferences e dispare o reparo automático.
                TerminateBrowserProcesses(browserName);

                cancellationToken.ThrowIfCancellationRequested();

                ExtractExtensionDetails(
                    app,
                    out var detectedBrowser,
                    out var profileDirectory,
                    out var extensionId,
                    out var extensionDirectory,
                    out var isFirefox);

                if (!string.IsNullOrWhiteSpace(detectedBrowser) && string.IsNullOrWhiteSpace(browserName))
                {
                    browserName = detectedBrowser;
                }

                if (isFirefox)
                {
                    CleanFirefoxProfile(profileDirectory, location, extensionId);
                }
                else if (!string.IsNullOrWhiteSpace(extensionId))
                {
                    CleanChromiumExtension(profileDirectory, extensionDirectory, location, extensionId);
                }
                else if (!string.IsNullOrWhiteSpace(location))
                {
                    if (Directory.Exists(location))
                    {
                        Directory.Delete(location, recursive: true);
                    }
                    else if (File.Exists(location))
                    {
                        File.Delete(location);
                    }
                }

                // 2. Limpar entradas de Registro (extensões externas, sideloading, políticas de forcelist)
                // e registrar bloqueio no ExtensionInstallBlocklist para impedir que o Chrome Sync
                // ou Edge Sync baixe a extensão novamente da nuvem.
                if (!string.IsNullOrWhiteSpace(extensionId))
                {
                    CleanRegistryAndPreventReinstall(browserName, extensionId);
                }
            }, cancellationToken);

            return new UninstallResult
            {
                App = app,
                Success = true,
                ExitCode = 0,
                Duration = TimeSpan.Zero
            };
        }
        catch (OperationCanceledException)
        {
            return Failure(app, "Operação cancelada pelo usuário.");
        }
        catch (UnauthorizedAccessException)
        {
            return Failure(app, "A extensão está protegida ou sem permissão para remoção. Feche o navegador e tente novamente.");
        }
        catch (IOException)
        {
            return Failure(app, "Não foi possível remover a extensão. Verifique se o navegador está completamente fechado e tente novamente.");
        }
        catch (Exception ex)
        {
            return Failure(app, ex.Message);
        }
    }

    private static UninstallResult Failure(InstalledApp app, string message) => new()
    {
        App = app,
        Success = false,
        ErrorMessage = message,
        Duration = TimeSpan.Zero
    };

    public static void TerminateBrowserProcesses(string browser)
    {
        var targetProcesses = GetBrowserProcessNames(browser);
        foreach (var procName in targetProcesses)
        {
            try
            {
                var processes = Process.GetProcessesByName(procName);
                foreach (var p in processes)
                {
                    try
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(2000);
                    }
                    catch { }
                }
            }
            catch { }
        }
    }

    private static string[] GetBrowserProcessNames(string browser)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(browser))
        {
            return new[] { "chrome", "msedge", "brave", "vivaldi", "opera", "firefox" };
        }

        if (browser.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) list.Add("chrome");
        if (browser.Contains("Edge", StringComparison.OrdinalIgnoreCase)) list.Add("msedge");
        if (browser.Contains("Brave", StringComparison.OrdinalIgnoreCase)) list.Add("brave");
        if (browser.Contains("Vivaldi", StringComparison.OrdinalIgnoreCase)) list.Add("vivaldi");
        if (browser.Contains("Opera", StringComparison.OrdinalIgnoreCase)) list.Add("opera");
        if (browser.Contains("Firefox", StringComparison.OrdinalIgnoreCase)) list.Add("firefox");

        return list.Count > 0 ? list.ToArray() : new[] { "chrome", "msedge", "brave", "vivaldi", "opera", "firefox" };
    }

    public static void ExtractExtensionDetails(
        InstalledApp app,
        out string browserName,
        out string profileDirectory,
        out string extensionId,
        out string extensionDirectory,
        out bool isFirefox)
    {
        browserName = app.Publisher ?? string.Empty;
        profileDirectory = string.Empty;
        extensionId = string.Empty;
        extensionDirectory = string.Empty;
        isFirefox = browserName.Contains("Firefox", StringComparison.OrdinalIgnoreCase) ||
                    (app.Id?.Contains("Firefox", StringComparison.OrdinalIgnoreCase) ?? false);

        // 1. Extrair ID a partir do formato padrão App.Id (Ex: "Google Chrome:Default:extensionId")
        if (!string.IsNullOrWhiteSpace(app.Id) && app.Id.Contains(':'))
        {
            var parts = app.Id.Split(':');
            if (parts.Length >= 3)
            {
                if (string.IsNullOrWhiteSpace(browserName)) browserName = parts[0];
                extensionId = parts[2];
            }
        }

        var location = app.InstallLocation;
        if (string.IsNullOrWhiteSpace(location)) return;

        // 2. Extrair informações a partir do caminho físico
        DirectoryInfo? current = Directory.Exists(location)
            ? new DirectoryInfo(location)
            : File.Exists(location)
                ? new FileInfo(location).Directory
                : null;

        DirectoryInfo? candidateExtDir = null;

        while (current != null)
        {
            if (current.Name.Equals("Extensions", StringComparison.OrdinalIgnoreCase) ||
                current.Name.Equals("extensions", StringComparison.OrdinalIgnoreCase))
            {
                profileDirectory = current.Parent?.FullName ?? string.Empty;
                if (candidateExtDir != null)
                {
                    extensionDirectory = candidateExtDir.FullName;
                    if (string.IsNullOrWhiteSpace(extensionId))
                    {
                        extensionId = candidateExtDir.Name;
                    }
                }
                break;
            }

            candidateExtDir = current;
            current = current.Parent;
        }

        if (isFirefox)
        {
            if (string.IsNullOrWhiteSpace(extensionId))
            {
                extensionId = Path.GetFileNameWithoutExtension(location);
            }
            if (string.IsNullOrWhiteSpace(extensionDirectory) && Directory.Exists(location))
            {
                extensionDirectory = location;
            }
        }
        else if (string.IsNullOrWhiteSpace(extensionDirectory) && !string.IsNullOrWhiteSpace(profileDirectory) && !string.IsNullOrWhiteSpace(extensionId))
        {
            extensionDirectory = Path.Combine(profileDirectory, "Extensions", extensionId);
        }
    }

    private static void CleanChromiumExtension(string profileDirectory, string extensionDirectory, string? location, string extensionId)
    {
        // 1. Atualizar Preferences e Secure Preferences antes de apagar a pasta
        if (!string.IsNullOrWhiteSpace(profileDirectory))
        {
            RemoveChromiumPreferenceEntry(profileDirectory, extensionId);
        }

        // 2. Excluir pasta principal da extensão
        if (!string.IsNullOrWhiteSpace(extensionDirectory) && Directory.Exists(extensionDirectory))
        {
            try { Directory.Delete(extensionDirectory, recursive: true); } catch { }
        }
        else if (!string.IsNullOrWhiteSpace(location) && Directory.Exists(location))
        {
            try { Directory.Delete(location, recursive: true); } catch { }
        }

        if (string.IsNullOrWhiteSpace(profileDirectory) || !Directory.Exists(profileDirectory)) return;

        // 3. Excluir pastas residuais de configurações locais, sincronizadas e armazenamento
        var foldersToDelete = new[]
        {
            Path.Combine(profileDirectory, "Local Extension Settings", extensionId),
            Path.Combine(profileDirectory, "Sync Extension Settings", extensionId),
            Path.Combine(profileDirectory, "Managed Extension Settings", extensionId),
            Path.Combine(profileDirectory, "Storage", "ext", extensionId)
        };

        foreach (var folder in foldersToDelete)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch { }
        }

        // 4. Limpar regras, scripts declarativos e caches
        var ruleFolders = new[]
        {
            Path.Combine(profileDirectory, "Extension Rules"),
            Path.Combine(profileDirectory, "Extension Scripts")
        };

        foreach (var folder in ruleFolders)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    foreach (var file in Directory.EnumerateFiles(folder, $"*{extensionId}*", SearchOption.AllDirectories))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch { }
        }

        // 5. Limpar bancos de dados IndexedDB e Web SQL da extensão
        try
        {
            var indexedDbDir = Path.Combine(profileDirectory, "IndexedDB");
            if (Directory.Exists(indexedDbDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(indexedDbDir, $"chrome-extension_{extensionId}_*"))
                {
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
                foreach (var file in Directory.EnumerateFiles(indexedDbDir, $"chrome-extension_{extensionId}_*"))
                {
                    try { File.Delete(file); } catch { }
                }
            }

            var databasesDir = Path.Combine(profileDirectory, "databases");
            if (Directory.Exists(databasesDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(databasesDir, $"chrome-extension_{extensionId}_*"))
                {
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
            }
        }
        catch { }
    }

    private static void RemoveChromiumPreferenceEntry(string profileDirectory, string extensionId)
    {
        if (!Directory.Exists(profileDirectory)) return;

        foreach (var fileName in new[] { "Preferences", "Secure Preferences" })
        {
            var path = Path.Combine(profileDirectory, fileName);
            if (!File.Exists(path)) continue;
            CleanJsonPreferences(path, extensionId);
        }
    }

    private static void CleanJsonPreferences(string path, string extensionId)
    {
        try
        {
            var text = File.ReadAllText(path);
            var root = JsonNode.Parse(text) as JsonObject;
            if (root == null) return;

            bool modified = false;

            // 1. Remover de extensions.settings
            if (root["extensions"]?["settings"] is JsonObject settings && settings.ContainsKey(extensionId))
            {
                settings.Remove(extensionId);
                modified = true;
            }

            // 2. Remover assinatura MAC de protection.macs
            if (root["protection"]?["macs"]?["extensions"]?["settings"] is JsonObject macSettings && macSettings.ContainsKey(extensionId))
            {
                macSettings.Remove(extensionId);
                modified = true;
            }

            // 3. Remover de pinned_extensions (extensões fixadas na barra)
            if (root["extensions"]?["pinned_extensions"] is JsonArray pinned)
            {
                for (int i = pinned.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(pinned[i]?.GetValue<string>(), extensionId, StringComparison.OrdinalIgnoreCase))
                    {
                        pinned.RemoveAt(i);
                        modified = true;
                    }
                }
            }

            // 4. Remover de toolbar
            if (root["extensions"]?["toolbar"] is JsonArray toolbar)
            {
                for (int i = toolbar.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(toolbar[i]?.GetValue<string>(), extensionId, StringComparison.OrdinalIgnoreCase))
                    {
                        toolbar.RemoveAt(i);
                        modified = true;
                    }
                }
            }

            // 5. Remover de commands (atalhos)
            if (root["extensions"]?["commands"] is JsonObject commands && commands.ContainsKey(extensionId))
            {
                commands.Remove(extensionId);
                modified = true;
            }

            // 6. REGISTRO CRUCIAL NO CHROMIUM: external_uninstalls
            // O Chromium usa esta lista para saber que o usuário desinstalou a extensão,
            // impedindo que provedores externos ou serviços de sincronização a instalem de novo.
            if (root["extensions"] is JsonObject extNode)
            {
                if (extNode["external_uninstalls"] is not JsonArray uninstalls)
                {
                    uninstalls = new JsonArray();
                    extNode["external_uninstalls"] = uninstalls;
                }

                bool alreadyTracked = false;
                foreach (var node in uninstalls)
                {
                    if (string.Equals(node?.GetValue<string>(), extensionId, StringComparison.OrdinalIgnoreCase))
                    {
                        alreadyTracked = true;
                        break;
                    }
                }

                if (!alreadyTracked)
                {
                    uninstalls.Add(extensionId);
                    modified = true;
                }
            }

            if (modified)
            {
                var temporaryPath = path + ".tkm.tmp";
                var options = new JsonSerializerOptions { WriteIndented = false };
                File.WriteAllText(temporaryPath, root.ToJsonString(options));
                try
                {
                    File.Replace(temporaryPath, path, null);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Move(temporaryPath, path, overwrite: true);
                }
                finally
                {
                    if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                }
            }
        }
        catch { }
    }

    private static void CleanFirefoxProfile(string profileDirectory, string? location, string extensionId)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(location))
            {
                if (File.Exists(location)) File.Delete(location);
                else if (Directory.Exists(location)) Directory.Delete(location, recursive: true);
            }

            if (!string.IsNullOrWhiteSpace(profileDirectory) && Directory.Exists(profileDirectory))
            {
                var xpiPath = Path.Combine(profileDirectory, "extensions", extensionId + ".xpi");
                if (File.Exists(xpiPath)) File.Delete(xpiPath);

                var extDirPath = Path.Combine(profileDirectory, "extensions", extensionId);
                if (Directory.Exists(extDirPath)) Directory.Delete(extDirPath, recursive: true);

                var extData = Path.Combine(profileDirectory, "extension-data", extensionId);
                if (Directory.Exists(extData)) Directory.Delete(extData, recursive: true);

                var storageDefault = Path.Combine(profileDirectory, "storage", "default");
                if (Directory.Exists(storageDefault))
                {
                    foreach (var dir in Directory.EnumerateDirectories(storageDefault, $"*moz-extension*{extensionId}*"))
                    {
                        try { Directory.Delete(dir, recursive: true); } catch { }
                    }
                }

                var extensionsJsonPath = Path.Combine(profileDirectory, "extensions.json");
                if (File.Exists(extensionsJsonPath))
                {
                    var text = File.ReadAllText(extensionsJsonPath);
                    var root = JsonNode.Parse(text) as JsonObject;
                    if (root?["addons"] is JsonArray addons)
                    {
                        bool modified = false;
                        for (int i = addons.Count - 1; i >= 0; i--)
                        {
                            var addon = addons[i] as JsonObject;
                            var id = addon?["id"]?.GetValue<string>();
                            if (string.Equals(id, extensionId, StringComparison.OrdinalIgnoreCase))
                            {
                                addons.RemoveAt(i);
                                modified = true;
                            }
                        }

                        if (modified)
                        {
                            File.WriteAllText(extensionsJsonPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
                        }
                    }
                }

                var startupCache = Path.Combine(profileDirectory, "addonStartup.json.lz4");
                if (File.Exists(startupCache)) File.Delete(startupCache);
            }
        }
        catch { }
    }

    public static void CleanRegistryAndPreventReinstall(string browserName, string extensionId)
    {
        if (string.IsNullOrWhiteSpace(extensionId)) return;

        // 1. Provedores Chromium (Google Chrome, Microsoft Edge, Brave)
        var chromiumTargets = new List<(string ExtKey, string ForceKey, string BlockKey)>();

        if (browserName.Contains("Chrome", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(browserName))
        {
            chromiumTargets.Add((@"Software\Google\Chrome\Extensions", @"Software\Policies\Google\Chrome\ExtensionInstallForcelist", @"Software\Policies\Google\Chrome\ExtensionInstallBlocklist"));
        }
        if (browserName.Contains("Edge", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(browserName))
        {
            chromiumTargets.Add((@"Software\Microsoft\Edge\Extensions", @"Software\Policies\Microsoft\Edge\ExtensionInstallForcelist", @"Software\Policies\Microsoft\Edge\ExtensionInstallBlocklist"));
        }
        if (browserName.Contains("Brave", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(browserName))
        {
            chromiumTargets.Add((@"Software\BraveSoftware\Brave\Extensions", @"Software\Policies\BraveSoftware\Brave\ExtensionInstallForcelist", @"Software\Policies\BraveSoftware\Brave\ExtensionInstallBlocklist"));
        }

        foreach (var (extKey, forceKey, blockKey) in chromiumTargets)
        {
            // Excluir chaves de extensão externa que ordenam o navegador a instalar ao abrir
            DeleteRegistrySubKeyTree(Registry.CurrentUser, extKey, extensionId);
            DeleteRegistrySubKeyTree(Registry.LocalMachine, extKey, extensionId);
            DeleteRegistrySubKeyTree(Registry.LocalMachine, @"Software\WOW6432Node\" + extKey.Substring(@"Software\".Length), extensionId);

            // Remover de políticas forçadas (ExtensionInstallForcelist)
            RemoveFromExtensionForcelist(Registry.CurrentUser, forceKey, extensionId);
            RemoveFromExtensionForcelist(Registry.LocalMachine, forceKey, extensionId);

            // Adicionar ao ExtensionInstallBlocklist do usuário:
            // Impede definitivamente que a sincronização da nuvem (Google Sync / Edge Sync) rebaixe a extensão!
            AddToExtensionBlocklist(Registry.CurrentUser, blockKey, extensionId);
        }

        // 2. Chaves do Mozilla Firefox
        if (browserName.Contains("Firefox", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(browserName))
        {
            CleanFirefoxRegistry(Registry.CurrentUser, @"Software\Mozilla\Firefox\Extensions", extensionId);
            CleanFirefoxRegistry(Registry.LocalMachine, @"Software\Mozilla\Firefox\Extensions", extensionId);
            CleanFirefoxRegistry(Registry.LocalMachine, @"Software\WOW6432Node\Mozilla\Firefox\Extensions", extensionId);
        }
    }

    private static void AddToExtensionBlocklist(RegistryKey rootHive, string policySubKey, string extensionId)
    {
        try
        {
            using var key = rootHive.CreateSubKey(policySubKey, writable: true);
            if (key == null) return;

            var existingValues = key.GetValueNames();
            int maxIndex = 0;
            foreach (var valName in existingValues)
            {
                var valData = key.GetValue(valName)?.ToString();
                if (string.Equals(valData, extensionId, StringComparison.OrdinalIgnoreCase))
                {
                    return; // Já está bloqueada contra reinstalação
                }
                if (int.TryParse(valName, out var idx) && idx > maxIndex)
                {
                    maxIndex = idx;
                }
            }

            key.SetValue((maxIndex + 1).ToString(), extensionId, RegistryValueKind.String);
        }
        catch { }
    }

    private static void RemoveFromExtensionForcelist(RegistryKey rootHive, string policySubKey, string extensionId)
    {
        try
        {
            using var key = rootHive.OpenSubKey(policySubKey, writable: true);
            if (key == null) return;

            foreach (var valName in key.GetValueNames())
            {
                var valData = key.GetValue(valName)?.ToString();
                if (!string.IsNullOrEmpty(valData) && valData.Contains(extensionId, StringComparison.OrdinalIgnoreCase))
                {
                    key.DeleteValue(valName, throwOnMissingValue: false);
                }
            }
        }
        catch { }
    }

    private static void DeleteRegistrySubKeyTree(RegistryKey rootHive, string parentSubKey, string subKeyToDelete)
    {
        try
        {
            using var key = rootHive.OpenSubKey(parentSubKey, writable: true);
            if (key != null)
            {
                key.DeleteSubKeyTree(subKeyToDelete, throwOnMissingSubKey: false);
            }
        }
        catch { }
    }

    private static void CleanFirefoxRegistry(RegistryKey rootHive, string extensionsSubKey, string extensionId)
    {
        try
        {
            using var key = rootHive.OpenSubKey(extensionsSubKey, writable: true);
            if (key == null) return;

            foreach (var valName in key.GetValueNames())
            {
                var valData = key.GetValue(valName)?.ToString();
                if (valName.Contains(extensionId, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(valData) && valData.Contains(extensionId, StringComparison.OrdinalIgnoreCase)))
                {
                    key.DeleteValue(valName, throwOnMissingValue: false);
                }
            }
        }
        catch { }
    }
}
