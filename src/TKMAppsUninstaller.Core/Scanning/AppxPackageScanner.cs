using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TKMAppsUninstaller.Core.Models;

namespace TKMAppsUninstaller.Core.Scanning;

public class AppxPackageScanner : IAppScanner
{
    private class AppxJsonEntry
    {
        public string? Name { get; set; }
        public string? PackageFullName { get; set; }
        public string? Publisher { get; set; }
        public string? Version { get; set; }
        public string? InstallLocation { get; set; }
        public bool NonRemovable { get; set; }
    }

    public async Task<IReadOnlyList<InstalledApp>> ScanAsync(CancellationToken cancellationToken = default)
    {
        return await Task.Run(async () =>
        {
            var apps = new List<InstalledApp>();

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -Command \"Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable } | Select-Object Name, PackageFullName, Publisher, Version, InstallLocation | ConvertTo-Json -Compress\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var process = new Process { StartInfo = psi };
                process.Start();

                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                try
                {
                    await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
                }
                catch (TimeoutException)
                {
                    try { process.Kill(); } catch { }
                    return apps;
                }

                var json = await outputTask;
                if (string.IsNullOrWhiteSpace(json)) return apps;

                json = json.Trim();

                List<AppxJsonEntry>? entries = null;
                if (json.StartsWith("["))
                {
                    entries = JsonSerializer.Deserialize<List<AppxJsonEntry>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }
                else if (json.StartsWith("{"))
                {
                    var single = JsonSerializer.Deserialize<AppxJsonEntry>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (single != null) entries = [single];
                }

                if (entries != null)
                {
                    foreach (var entry in entries)
                    {
                        if (string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.PackageFullName))
                            continue;

                        // Filter out internal system frameworks
                        if (entry.Name.StartsWith("Microsoft.NET.", StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.StartsWith("Microsoft.VCLibs", StringComparison.OrdinalIgnoreCase) ||
                            entry.Name.StartsWith("Microsoft.UI.Xaml", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var displayName = CleanDisplayName(entry.Name);

                        apps.Add(new InstalledApp
                        {
                            Id = entry.PackageFullName,
                            DisplayName = displayName,
                            DisplayVersion = entry.Version ?? string.Empty,
                            Publisher = CleanPublisher(entry.Publisher),
                            InstallLocation = entry.InstallLocation,
                            PackageFullName = entry.PackageFullName,
                            Kind = AppKind.WindowsStoreApp,
                            InstallerType = InstallerType.AppX,
                            Is64Bit = true,
                            UninstallString = $"powershell -NoProfile -Command \"Remove-AppxPackage -Package '{entry.PackageFullName}'\"",
                            QuietUninstallString = $"powershell -NoProfile -Command \"Remove-AppxPackage -Package '{entry.PackageFullName}'\""
                        });
                    }
                }
            }
            catch
            {
                // Graceful fallback if PowerShell is disabled or restricted
            }

            return apps;
        }, cancellationToken);
    }

    private static string CleanDisplayName(string rawName)
    {
        // Many packages are e.g. "Microsoft.WindowsCalculator" -> "Windows Calculator"
        // or "SpotifyAB.SpotifyMusic" -> "Spotify Music"
        var parts = rawName.Split('.');
        if (parts.Length > 1)
        {
            var last = parts[^1];
            // Split CamelCase into readable words: WindowsCalculator -> Windows Calculator
            return System.Text.RegularExpressions.Regex.Replace(last, "([a-z])([A-Z])", "$1 $2");
        }
        return rawName;
    }

    private static string CleanPublisher(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Microsoft Corporation";
        // CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond...
        if (raw.Contains("CN=", StringComparison.OrdinalIgnoreCase))
        {
            var match = System.Text.RegularExpressions.Regex.Match(raw, @"CN=([^,]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success) return match.Groups[1].Value.Trim();
        }
        return raw;
    }
}
