using System;
using Microsoft.Win32;

namespace TKMAppsUninstaller.Core.Models;

public enum LeftoverType
{
    Directory,
    File,
    RegistryKey,
    RegistryValue
}

public enum SafetyLevel
{
    Safe,       // Very specific to the app (e.g. AppData\Local\Vendor\AppName)
    Medium,     // Contains name match but might share parent directory
    HighRisk    // System folder or shared library
}

public class LeftoverItem
{
    public required string Path { get; init; }
    public LeftoverType ItemType { get; init; }
    public SafetyLevel Safety { get; init; } = SafetyLevel.Safe;
    public string Description { get; init; } = string.Empty;
    public bool IsSelected { get; set; } = true;
    public long SizeBytes { get; init; }
    public string? RegistryKeyPath { get; init; }
    public string? ValueName { get; init; }
    public RegistryView? RegistryView { get; init; }

    public string FormattedSize
    {
        get
        {
            if (SizeBytes <= 0) return "-";
            const double KB = 1024.0;
            const double MB = KB * 1024.0;
            if (SizeBytes >= MB) return $"{SizeBytes / MB:F2} MB";
            if (SizeBytes >= KB) return $"{SizeBytes / KB:F1} KB";
            return $"{SizeBytes} B";
        }
    }
}

public class UninstallResult
{
    public required InstalledApp App { get; init; }
    public bool Success { get; set; }
    public bool IsMissingExecutable { get; set; }
    public bool WasCancelledByUser { get; set; }
    public bool StillInstalled { get; set; }
    public bool RequiresForcedCleanup { get; set; }
    public int? ExitCode { get; set; }
    public string? ErrorMessage { get; set; }
    public TimeSpan Duration { get; set; }
}
