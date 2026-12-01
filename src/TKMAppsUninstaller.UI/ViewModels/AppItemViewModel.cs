using System;
using System.Windows.Media;
using TKMAppsUninstaller.Core.Models;
using TKMAppsUninstaller.UI.Utils;

namespace TKMAppsUninstaller.UI.ViewModels;

public class AppItemViewModel : ObservableObject
{
    private bool _isSelected;
    private readonly Action? _onSelectionChanged;
    private ImageSource? _appIcon;
    private bool _iconLoaded;

    public InstalledApp Model { get; }

    public AppItemViewModel(InstalledApp model, Action? onSelectionChanged = null)
    {
        Model = model;
        _onSelectionChanged = onSelectionChanged;
        InitAvatar();
    }

    public string DisplayName => Model.DisplayName;
    public string DisplayVersion
    {
        get
        {
            if (IsUpdateAvailable && !string.IsNullOrWhiteSpace(AvailableVersion))
            {
                var cur = string.IsNullOrWhiteSpace(Model.DisplayVersion) || Model.DisplayVersion.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                    ? "Atual"
                    : Model.DisplayVersion;
                return $"{cur} ➔ {AvailableVersion}";
            }
            return string.IsNullOrEmpty(Model.DisplayVersion) ? "-" : Model.DisplayVersion;
        }
    }
    public string Publisher => string.IsNullOrEmpty(Model.Publisher) || Model.Publisher.Equals("winget", StringComparison.OrdinalIgnoreCase)
        ? "Desconhecido"
        : Model.Publisher;
    public string FormattedSize => Model.FormattedSize;
    public string FormattedDate => Model.FormattedDate;
    public long SizeBytes => Model.EstimatedSizeBytes;
    public DateTime? InstallDate => Model.InstallDate;
    public string? InstallLocation => Model.InstallLocation;
    public string? DisplayIcon => Model.DisplayIcon;
    public string? AvailableVersion => Model.AvailableVersion;
    public bool IsUpdateAvailable => !string.IsNullOrWhiteSpace(Model.WingetId);
    public AppKind Kind => Model.Kind;
    public InstallerType InstallerType => Model.InstallerType;
    public bool CanQuietUninstall => Model.CanQuietUninstall;
    public bool Is64Bit => Model.Is64Bit;

    public string InitialLetter => string.IsNullOrWhiteSpace(DisplayName) ? "?" : char.ToUpperInvariant(DisplayName[0]).ToString();

    public Brush AvatarBgBrush { get; private set; } = Brushes.Transparent;
    public Brush AvatarTextBrush { get; private set; } = Brushes.Black;

    public ImageSource? AppIcon
    {
        get
        {
            if (!_iconLoaded)
            {
                _iconLoaded = true;
                _appIcon = IconHelper.GetAppIcon(Model.DisplayIcon, Model.InstallLocation, Model.UninstallString);
            }
            return _appIcon;
        }
    }

    public bool HasAppIcon => AppIcon != null;

    public string CategoryTag => Model.Kind switch
    {
        _ when IsUpdateAvailable && !string.IsNullOrWhiteSpace(AvailableVersion) => "Atualização",
        _ when Model.IsBrowserExtension => "Extensão",
        AppKind.WindowsStoreApp => "Loja",
        AppKind.SystemComponent => "Sistema",
        _ => "Usuário"
    };

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                Model.IsSelected = value;
                _onSelectionChanged?.Invoke();
            }
        }
    }

    private void InitAvatar()
    {
        (string bg, string fg)[] palettes =
        {
            ("#F3E8FF", "#7E22CE"),
            ("#E0F2FE", "#0284C7"),
            ("#FFE4E6", "#E11D48"),
            ("#DCFCE7", "#15803D"),
            ("#FEF3C7", "#B45309"),
            ("#E0E7FF", "#4338CA")
        };

        var hash = Math.Abs(DisplayName.GetHashCode());
        var chosen = palettes[hash % palettes.Length];

        var bgCol = (Color)ColorConverter.ConvertFromString(chosen.bg);
        var fgCol = (Color)ColorConverter.ConvertFromString(chosen.fg);

        AvatarBgBrush = new SolidColorBrush(bgCol);
        AvatarTextBrush = new SolidColorBrush(fgCol);
        AvatarBgBrush.Freeze();
        AvatarTextBrush.Freeze();
    }
}
