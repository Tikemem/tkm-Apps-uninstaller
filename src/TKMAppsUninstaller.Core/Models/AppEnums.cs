namespace TKMAppsUninstaller.Core.Models;

public enum AppKind
{
    Win32Registry,
    WindowsStoreApp,
    SystemComponent
}

public enum InstallerType
{
    Msi,
    InnoSetup,
    Nsis,
    InstallShield,
    AdvancedInstaller,
    Squirrel,
    Burn,
    AppX,
    Unknown
}
