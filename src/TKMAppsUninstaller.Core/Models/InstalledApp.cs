using System;

namespace TKMAppsUninstaller.Core.Models;

public class InstalledApp
{
    public required string Id { get; init; }
    public required string DisplayName { get; set; }
    public string DisplayVersion { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public DateTime? InstallDate { get; set; }
    public long EstimatedSizeBytes { get; set; }
    public string? InstallLocation { get; set; }
    public string? UninstallString { get; set; }
    public string? QuietUninstallString { get; set; }
    public string? DisplayIcon { get; set; }
    public AppKind Kind { get; set; } = AppKind.Win32Registry;
    public InstallerType InstallerType { get; set; } = InstallerType.Unknown;
    public bool Is64Bit { get; set; }
    public bool IsSystemComponent { get; set; }
    public string? RegistryKeyPath { get; set; }
    public string? PackageFullName { get; set; } // For UWP / AppX
    public string? WingetId { get; set; }
    public string? AvailableVersion { get; set; }
    public bool IsBrowserExtension { get; set; }
    public bool IsSelected { get; set; }

    public string FormattedSize
    {
        get
        {
            if (EstimatedSizeBytes <= 0) return "Desconhecido";
            const double KB = 1024.0;
            const double MB = KB * 1024.0;
            const double GB = MB * 1024.0;

            if (EstimatedSizeBytes >= GB)
                return $"{EstimatedSizeBytes / GB:F2} GB";
            if (EstimatedSizeBytes >= MB)
                return $"{EstimatedSizeBytes / MB:F2} MB";
            if (EstimatedSizeBytes >= KB)
                return $"{EstimatedSizeBytes / KB:F1} KB";

            return $"{EstimatedSizeBytes} B";
        }
    }

    public string FormattedDate => InstallDate.HasValue 
        ? InstallDate.Value.ToString("dd/MM/yyyy") 
        : "Desconhecida";

    public bool CanQuietUninstall => !string.IsNullOrWhiteSpace(QuietUninstallString) 
        || InstallerType == InstallerType.Msi 
        || InstallerType == InstallerType.InnoSetup 
        || InstallerType == InstallerType.Nsis 
        || Kind == AppKind.WindowsStoreApp;
}
