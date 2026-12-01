using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Scanning;

/// <summary>
/// Localiza extensões instaladas nos perfis do usuário dos principais navegadores
/// (Chrome, Edge, Brave, Vivaldi, Opera e Firefox), extraindo nomes reais e ícones.
/// </summary>
public sealed class BrowserExtensionScanner : IAppScanner
{
    private sealed record BrowserRoot(string Name, string Root, string ExtensionsPath);

    public Task<IReadOnlyList<InstalledApp>> ScanAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Scan(cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<InstalledApp> Scan(CancellationToken cancellationToken)
    {
        var result = new List<InstalledApp>();
        foreach (var profile in GetUserProfiles())
        {
            var local = Path.Combine(profile, "AppData", "Local");
            var roaming = Path.Combine(profile, "AppData", "Roaming");
            var roots = new List<BrowserRoot>
            {
                new("Google Chrome", Path.Combine(local, "Google", "Chrome", "User Data"), "Extensions"),
                new("Microsoft Edge", Path.Combine(local, "Microsoft", "Edge", "User Data"), "Extensions"),
                new("Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"), "Extensions"),
                new("Vivaldi", Path.Combine(local, "Vivaldi", "User Data"), "Extensions"),
                new("Opera", Path.Combine(roaming, "Opera Software", "Opera Stable"), "Extensions"),
                new("Opera GX", Path.Combine(roaming, "Opera Software", "Opera GX Stable"), "Extensions")
            };

            foreach (var root in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ScanChromiumRoot(root, result, cancellationToken);
            }

            ScanFirefox(roaming, result, cancellationToken);
        }

        return result.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<string> GetUserProfiles()
    {
        var profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddProfile(profiles, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        AddProfile(profiles, Environment.GetEnvironmentVariable("USERPROFILE"));
        AddProfile(profiles, AppContext.BaseDirectory);

        // O aplicativo pode ser iniciado por um contexto técnico diferente do
        // usuário que possui o Firefox. Procura também perfis Windows acessíveis.
        try
        {
            var usersRoot = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users");
            foreach (var profile in SafeDirectories(usersRoot))
            {
                var name = Path.GetFileName(profile);
                if (name.Equals("Public", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Default", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Default User", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("All Users", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AddProfile(profiles, profile);
            }
        }
        catch { }

        return profiles;
    }

    private static void AddProfile(HashSet<string> profiles, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string normalized;
        try
        {
            normalized = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        }
        catch
        {
            return;
        }

        var marker = normalized.IndexOf("\\Users\\", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            var start = marker + "\\Users\\".Length;
            var separator = normalized.IndexOf(Path.DirectorySeparatorChar, start);
            var profile = separator >= 0 ? normalized[..separator] : normalized;
            if (Directory.Exists(profile)) profiles.Add(profile);
        }
        else if (Directory.Exists(normalized))
        {
            profiles.Add(normalized);
        }
    }

    private static void ScanChromiumRoot(BrowserRoot browser, List<InstalledApp> result, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(browser.Root)) return;

        var profileDirectories = new List<string>();
        try
        {
            profileDirectories.AddRange(Directory.EnumerateDirectories(browser.Root));
        }
        catch { return; }

        if (Directory.Exists(Path.Combine(browser.Root, browser.ExtensionsPath)))
        {
            profileDirectories.Add(browser.Root);
        }

        foreach (var profile in profileDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var extensions = Path.Combine(profile, browser.ExtensionsPath);
            if (!Directory.Exists(extensions)) continue;

            IEnumerable<string> extensionDirectories;
            try { extensionDirectories = Directory.EnumerateDirectories(extensions); }
            catch { continue; }

            foreach (var extensionDirectory in extensionDirectories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var versions = SafeDirectories(extensionDirectory).ToList();
                var candidates = versions.Count == 0 ? new[] { extensionDirectory } : versions.ToArray();
                var manifestDirectory = candidates
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(path => File.Exists(Path.Combine(path, "manifest.json")));
                if (manifestDirectory == null) continue;

                var manifest = ReadManifest(Path.Combine(manifestDirectory, "manifest.json"));
                var id = Path.GetFileName(extensionDirectory);
                var profileName = Path.GetFileName(profile);
                var displayName = ResolveExtensionName(manifest, manifestDirectory, id);
                var version = GetManifestText(manifest, "version") ?? string.Empty;
                var location = manifestDirectory;
                var iconPath = ResolveChromiumIcon(manifest, manifestDirectory);

                result.Add(CreateExtension(
                    $"{browser.Name}:{profileName}:{id}",
                    displayName,
                    version,
                    browser.Name,
                    location,
                    GetDirectorySize(extensionDirectory),
                    iconPath));
            }
        }
    }

    private static void ScanFirefox(string roaming, List<InstalledApp> result, CancellationToken cancellationToken)
    {
        var firefoxDir = Path.Combine(roaming, "Mozilla", "Firefox");
        if (!Directory.Exists(firefoxDir)) return;

        var profileDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Ler perfis do profiles.ini
        var profilesIni = Path.Combine(firefoxDir, "profiles.ini");
        if (File.Exists(profilesIni))
        {
            ParseFirefoxProfilesIni(firefoxDir, profilesIni, profileDirs);
        }

        // 2. Ler diretórios em Profiles
        var profilesRoot = Path.Combine(firefoxDir, "Profiles");
        if (Directory.Exists(profilesRoot))
        {
            foreach (var p in SafeDirectories(profilesRoot))
            {
                profileDirs.Add(p);
            }
        }

        foreach (var profile in profileDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var profileName = Path.GetFileName(profile);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // A. Ler extensions.json (catálogo oficial completo do Firefox)
            var extensionsJsonPath = Path.Combine(profile, "extensions.json");
            if (File.Exists(extensionsJsonPath))
            {
                ScanFirefoxExtensionsJson(profile, profileName, extensionsJsonPath, result, seenIds, cancellationToken);
            }

            // B. Varredura residual na pasta 'extensions' para outros arquivos .xpi
            var extensionsDir = Path.Combine(profile, "extensions");
            if (Directory.Exists(extensionsDir))
            {
                ScanFirefoxExtensionsFolder(profile, profileName, extensionsDir, result, seenIds, cancellationToken);
            }
        }
    }

    private static void ParseFirefoxProfilesIni(string firefoxDir, string iniPath, HashSet<string> profileDirs)
    {
        try
        {
            var lines = File.ReadAllLines(iniPath);
            bool isRelative = true;
            string? path = null;

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.StartsWith("[Profile", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        var full = isRelative ? Path.Combine(firefoxDir, path.Replace('/', Path.DirectorySeparatorChar)) : path;
                        if (Directory.Exists(full)) profileDirs.Add(full);
                    }
                    isRelative = true;
                    path = null;
                }
                else if (line.StartsWith("IsRelative=", StringComparison.OrdinalIgnoreCase))
                {
                    isRelative = line.Substring(11).Trim() == "1";
                }
                else if (line.StartsWith("Path=", StringComparison.OrdinalIgnoreCase))
                {
                    path = line.Substring(5).Trim();
                }
            }

            if (!string.IsNullOrWhiteSpace(path))
            {
                var full = isRelative ? Path.Combine(firefoxDir, path.Replace('/', Path.DirectorySeparatorChar)) : path;
                if (Directory.Exists(full)) profileDirs.Add(full);
            }
        }
        catch { }
    }

    private static void ScanFirefoxExtensionsJson(
        string profile,
        string profileName,
        string extensionsJsonPath,
        List<InstalledApp> result,
        HashSet<string> seenIds,
        CancellationToken cancellationToken)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(extensionsJsonPath));
            if (!doc.RootElement.TryGetProperty("addons", out var addons) || addons.ValueKind != JsonValueKind.Array)
                return;

            foreach (var addon in addons.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Filtrar apenas extensões (ignorar temas, dicionários, pacotes de idiomas)
                var type = addon.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (!string.Equals(type, "extension", StringComparison.OrdinalIgnoreCase)) continue;

                var id = addon.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || !seenIds.Add(id)) continue;

                // Ignorar complementos internos ocultos da Mozilla (ex: newtab@mozilla.org)
                bool isHidden = addon.TryGetProperty("hidden", out var h) && h.GetBoolean();
                var location = addon.TryGetProperty("location", out var loc) ? loc.GetString() : null;
                if (isHidden && string.Equals(location, "app-builtin", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var version = addon.TryGetProperty("version", out var v) ? v.GetString() ?? string.Empty : string.Empty;
                var path = addon.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path)))
                {
                    path = Path.Combine(profile, "extensions", id + ".xpi");
                    if (!File.Exists(path))
                    {
                        path = Path.Combine(profile, "extensions", id);
                    }
                }

                var displayName = ResolveFirefoxAddonName(addon, id);
                var iconPath = ResolveFirefoxIcon(addon, path, id);

                long size = 0;
                if (File.Exists(path)) size = new FileInfo(path).Length;
                else if (Directory.Exists(path)) size = GetDirectorySize(path);

                result.Add(CreateExtension(
                    $"Mozilla Firefox:{profileName}:{id}",
                    displayName,
                    version,
                    "Mozilla Firefox",
                    path,
                    size,
                    iconPath));
            }
        }
        catch { }
    }

    private static void ScanFirefoxExtensionsFolder(
        string profile,
        string profileName,
        string extensionsDir,
        List<InstalledApp> result,
        HashSet<string> seenIds,
        CancellationToken cancellationToken)
    {
        foreach (var item in SafeFiles(extensionsDir, "*.xpi").Concat(SafeDirectories(extensionsDir)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(item);
            if (!seenIds.Add(id)) continue;

            var manifest = ReadFirefoxManifest(item);
            var displayName = ResolveExtensionName(manifest, item, id);
            var version = GetManifestText(manifest, "version") ?? string.Empty;
            var iconPath = ResolveFirefoxIcon(default, item, id);

            result.Add(CreateExtension(
                $"Mozilla Firefox:{profileName}:{id}",
                displayName,
                version,
                "Mozilla Firefox",
                item,
                GetSize(item),
                iconPath));
        }
    }

    private static string ResolveFirefoxAddonName(JsonElement addon, string fallbackId)
    {
        // 1. Procurar nas traduções locais do addon (pt-BR, pt, cultura atual)
        if (addon.TryGetProperty("locales", out var locales) && locales.ValueKind == JsonValueKind.Array)
        {
            var cultureCode = CultureInfo.CurrentUICulture.Name;
            var twoLetter = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

            foreach (var loc in locales.EnumerateArray())
            {
                if (loc.TryGetProperty("locales", out var locList) && locList.ValueKind == JsonValueKind.Array)
                {
                    foreach (var code in locList.EnumerateArray())
                    {
                        var cStr = code.GetString();
                        if (string.Equals(cStr, cultureCode, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(cStr, twoLetter, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(cStr, "pt-BR", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(cStr, "pt", StringComparison.OrdinalIgnoreCase))
                        {
                            if (loc.TryGetProperty("name", out var locName) && locName.ValueKind == JsonValueKind.String)
                            {
                                var n = locName.GetString();
                                if (!string.IsNullOrWhiteSpace(n) && !n.StartsWith("__MSG_")) return n.Trim();
                            }
                        }
                    }
                }
            }
        }

        // 2. defaultLocale.name
        if (addon.TryGetProperty("defaultLocale", out var defLoc) && defLoc.ValueKind == JsonValueKind.Object)
        {
            if (defLoc.TryGetProperty("name", out var defName) && defName.ValueKind == JsonValueKind.String)
            {
                var n = defName.GetString();
                if (!string.IsNullOrWhiteSpace(n) && !n.StartsWith("__MSG_")) return n.Trim();
            }
        }

        // 3. name direto
        if (addon.TryGetProperty("name", out var directName) && directName.ValueKind == JsonValueKind.String)
        {
            var n = directName.GetString();
            if (!string.IsNullOrWhiteSpace(n) && !n.StartsWith("__MSG_")) return n.Trim();
        }

        return fallbackId;
    }

    private static string? ResolveFirefoxIcon(JsonElement addon, string? xpiPath, string id)
    {
        try
        {
            foreach (var property in new[] { "icon64URL", "iconURL" })
            {
                if (addon.TryGetProperty(property, out var icon) && icon.ValueKind == JsonValueKind.String)
                {
                    var resolved = ResolveFirefoxIconReference(icon.GetString(), xpiPath, id);
                    if (resolved != null) return resolved;
                }
            }

            if (addon.TryGetProperty("icons", out var iconMap) && iconMap.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in new[] { "128", "64", "48", "32", "16" })
                {
                    if (iconMap.TryGetProperty(property, out var icon) && icon.ValueKind == JsonValueKind.String)
                    {
                        var resolved = ResolveFirefoxIconReference(icon.GetString(), xpiPath, id);
                        if (resolved != null) return resolved;
                    }
                }
            }

            var iconCacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TKMAppsUninstaller", "Icons");
            Directory.CreateDirectory(iconCacheDir);

            var safeId = string.Join("_", id.Split(Path.GetInvalidFileNameChars()));
            var cacheFile = Path.Combine(iconCacheDir, safeId + ".png");

            if (File.Exists(cacheFile) && new FileInfo(cacheFile).Length > 0)
            {
                return cacheFile;
            }

            // Extrair ícone de dentro do arquivo .xpi (arquivo ZIP)
            if (!string.IsNullOrWhiteSpace(xpiPath) && File.Exists(xpiPath) && xpiPath.EndsWith(".xpi", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(xpiPath);

                var manifestEntry = archive.GetEntry("manifest.json") ??
                    archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase));

                if (manifestEntry != null)
                {
                    try
                    {
                        using var mReader = new StreamReader(manifestEntry.Open());
                        using var mDoc = JsonDocument.Parse(mReader.ReadToEnd());
                        if (mDoc.RootElement.TryGetProperty("icons", out var iconsElem) && iconsElem.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var size in new[] { "128", "64", "48", "32", "16" })
                            {
                                if (iconsElem.TryGetProperty(size, out var pathElem) && pathElem.ValueKind == JsonValueKind.String)
                                {
                                    var iconRel = pathElem.GetString()?.TrimStart('/', '\\');
                                    if (!string.IsNullOrWhiteSpace(iconRel))
                                    {
                                        var target = archive.GetEntry(iconRel) ??
                                            archive.Entries.FirstOrDefault(e => e.FullName.Equals(iconRel, StringComparison.OrdinalIgnoreCase));
                                        if (target != null)
                                        {
                                            target.ExtractToFile(cacheFile, overwrite: true);
                                            return cacheFile;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

                var iconEntry = archive.Entries
                    .Where(e => e.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(e => e.Name.Contains("128") || e.Name.Contains("48") || e.Name.Contains("icon") || e.Name.Contains("logo"))
                    .FirstOrDefault();

                if (iconEntry != null)
                {
                    iconEntry.ExtractToFile(cacheFile, overwrite: true);
                    return cacheFile;
                }
            }
            else if (!string.IsNullOrWhiteSpace(xpiPath) && Directory.Exists(xpiPath))
            {
                var cand = Directory.GetFiles(xpiPath, "*.png", SearchOption.AllDirectories)
                    .OrderByDescending(f => f.Contains("128") || f.Contains("48") || f.Contains("icon"))
                    .FirstOrDefault();
                if (cand != null) return cand;
            }
        }
        catch { }

        return null;
    }

    private static string? ResolveFirefoxIconReference(string? reference, string? xpiPath, string id)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.StartsWith("moz-extension:", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var relative = reference.Trim().TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar);
            var baseDirectory = !string.IsNullOrWhiteSpace(xpiPath) && Directory.Exists(xpiPath)
                ? xpiPath
                : Path.GetDirectoryName(xpiPath ?? string.Empty);
            var direct = Path.IsPathRooted(reference) ? reference : Path.Combine(baseDirectory ?? string.Empty, relative);
            if (File.Exists(direct)) return direct;

            if (!string.IsNullOrWhiteSpace(xpiPath) && File.Exists(xpiPath) && xpiPath.EndsWith(".xpi", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(xpiPath);
                var entry = archive.GetEntry(relative) ?? archive.Entries.FirstOrDefault(e => e.FullName.Equals(relative, StringComparison.OrdinalIgnoreCase));
                if (entry == null) return null;

                var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TKMAppsUninstaller", "Icons");
                Directory.CreateDirectory(cacheDir);
                var extension = Path.GetExtension(entry.Name);
                if (string.IsNullOrWhiteSpace(extension)) extension = ".png";
                var safeId = string.Join("_", id.Split(Path.GetInvalidFileNameChars()));
                var cacheFile = Path.Combine(cacheDir, safeId + extension.ToLowerInvariant());
                entry.ExtractToFile(cacheFile, overwrite: true);
                return cacheFile;
            }
        }
        catch { }

        return null;
    }

    private static string ResolveExtensionName(JsonElement? manifest, string extensionDir, string fallbackId)
    {
        var rawName = GetManifestText(manifest, "name");
        if (string.IsNullOrWhiteSpace(rawName)) return fallbackId;

        // Se o nome estiver parametrizado com __MSG_chave__
        if (rawName.StartsWith("__MSG_", StringComparison.OrdinalIgnoreCase) && rawName.EndsWith("__"))
        {
            var key = rawName.Substring(6, rawName.Length - 8);
            var defaultLocale = GetManifestText(manifest, "default_locale") ?? "en";

            var localized = TryReadChromiumMessage(extensionDir, key, defaultLocale);
            if (!string.IsNullOrWhiteSpace(localized))
            {
                return localized;
            }

            return fallbackId;
        }

        return rawName;
    }

    private static string? TryReadChromiumMessage(string extensionDir, string key, string defaultLocale)
    {
        var localesDir = Path.Combine(extensionDir, "_locales");
        if (!Directory.Exists(localesDir)) return null;

        var candidates = new List<string>();
        var cultureName = CultureInfo.CurrentUICulture.Name.Replace('-', '_');
        var cultureTwoLetter = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

        candidates.Add(cultureName);
        candidates.Add(cultureTwoLetter);
        candidates.Add("pt_BR");
        candidates.Add("pt");
        if (!string.IsNullOrWhiteSpace(defaultLocale)) candidates.Add(defaultLocale);
        candidates.Add("en_US");
        candidates.Add("en");

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var msgFile = Path.Combine(localesDir, candidate, "messages.json");
            if (!File.Exists(msgFile)) continue;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(msgFile));
                if (doc.RootElement.TryGetProperty(key, out var keyElem) &&
                    keyElem.TryGetProperty("message", out var msgElem))
                {
                    var msg = msgElem.GetString();
                    if (!string.IsNullOrWhiteSpace(msg)) return msg.Trim();
                }
            }
            catch { }
        }

        return null;
    }

    private static string? ResolveChromiumIcon(JsonElement? manifest, string extensionDir)
    {
        if (manifest is JsonElement m && m.TryGetProperty("icons", out var iconsElem) && iconsElem.ValueKind == JsonValueKind.Object)
        {
            foreach (var size in new[] { "128", "64", "48", "32", "16", "256" })
            {
                if (iconsElem.TryGetProperty(size, out var pathElem) && pathElem.ValueKind == JsonValueKind.String)
                {
                    var rel = pathElem.GetString();
                    if (!string.IsNullOrWhiteSpace(rel))
                    {
                        var full = Path.Combine(extensionDir, rel.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(full)) return full;
                    }
                }
            }

            foreach (var icon in iconsElem.EnumerateObject().OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (icon.Value.ValueKind != JsonValueKind.String) continue;
                var rel = icon.Value.GetString();
                if (string.IsNullOrWhiteSpace(rel)) continue;
                var full = Path.Combine(extensionDir, rel.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full)) return full;
            }
        }

        foreach (var actionProp in new[] { "action", "browser_action" })
        {
            if (manifest is JsonElement mAction && mAction.TryGetProperty(actionProp, out var actElem) && actElem.ValueKind == JsonValueKind.Object)
            {
                if (actElem.TryGetProperty("default_icon", out var iconElem))
                {
                    if (iconElem.ValueKind == JsonValueKind.String)
                    {
                        var rel = iconElem.GetString();
                        if (!string.IsNullOrWhiteSpace(rel))
                        {
                            var full = Path.Combine(extensionDir, rel.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar));
                            if (File.Exists(full)) return full;
                        }
                    }
                    else if (iconElem.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var size in new[] { "38", "32", "48", "19", "16" })
                        {
                            if (iconElem.TryGetProperty(size, out var sizeElem) && sizeElem.ValueKind == JsonValueKind.String)
                            {
                                var rel = sizeElem.GetString();
                                if (!string.IsNullOrWhiteSpace(rel))
                                {
                                    var full = Path.Combine(extensionDir, rel.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar));
                                    if (File.Exists(full)) return full;
                                }
                            }

                            foreach (var icon in iconElem.EnumerateObject())
                            {
                                if (icon.Value.ValueKind != JsonValueKind.String) continue;
                                var rel = icon.Value.GetString();
                                if (string.IsNullOrWhiteSpace(rel)) continue;
                                var full = Path.Combine(extensionDir, rel.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar));
                                if (File.Exists(full)) return full;
                            }
                        }
                    }
                }
            }
        }

        try
        {
            var searchFolders = new[] { extensionDir, Path.Combine(extensionDir, "icons"), Path.Combine(extensionDir, "images") };
            foreach (var sDir in searchFolders)
            {
                if (!Directory.Exists(sDir)) continue;
                var candidate = Directory.GetFiles(sDir, "*.png", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(f => f.Contains("128") || f.Contains("48") || f.Contains("icon") || f.Contains("logo"))
                    .FirstOrDefault();
                if (candidate != null) return candidate;
            }
        }
        catch { }

        return null;
    }

    private static InstalledApp CreateExtension(
        string id,
        string name,
        string version,
        string browser,
        string location,
        long size,
        string? displayIcon = null)
    {
        return new InstalledApp
        {
            Id = id,
            DisplayName = name,
            DisplayVersion = version,
            Publisher = browser,
            InstallLocation = location,
            EstimatedSizeBytes = size,
            DisplayIcon = displayIcon,
            Kind = AppKind.Win32Registry,
            InstallerType = InstallerType.Unknown,
            IsBrowserExtension = true
        };
    }

    private static JsonElement? ReadManifest(string path)
    {
        try { return JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(path)); }
        catch { return null; }
    }

    private static JsonElement? ReadFirefoxManifest(string path)
    {
        try
        {
            if (Directory.Exists(path)) return ReadManifest(Path.Combine(path, "manifest.json"));
            if (!File.Exists(path)) return null;

            using var archive = ZipFile.OpenRead(path);
            var entry = archive.GetEntry("manifest.json") ?? archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            using var reader = new StreamReader(entry.Open());
            return JsonSerializer.Deserialize<JsonElement>(reader.ReadToEnd());
        }
        catch { return null; }
    }

    private static string? GetManifestText(JsonElement? manifest, string property)
    {
        if (manifest is not JsonElement value || !value.TryGetProperty(property, out var element)) return null;
        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try { return Directory.EnumerateDirectories(path).ToArray(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeFiles(string path, string pattern)
    {
        try { return Directory.EnumerateFiles(path, pattern).ToArray(); }
        catch { return Array.Empty<string>(); }
    }

    private static long GetSize(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : GetDirectorySize(path); }
        catch { return 0; }
    }

    private static long GetDirectorySize(string path)
    {
        try { return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length); }
        catch { return 0; }
    }
}
