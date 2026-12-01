using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TKMAppsUninstaller.UI.Services;

namespace TKMAppsUninstaller.UI.Views;

public partial class AppDialogWindow : Window
{
    public bool Accepted { get; private set; }

    public AppDialogWindow(string title, string message, DialogKind kind, string primaryText, string? secondaryText)
    {
        InitializeComponent();

        TitleText.Text = title;
        MessageText.Text = message;
        PrimaryText.Text = primaryText;

        if (string.IsNullOrWhiteSpace(secondaryText))
        {
            SecondaryButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            SecondaryButton.Visibility = Visibility.Visible;
            SecondaryText.Text = secondaryText;
        }

        ApplyKind(kind);

        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => PrimaryButton.Focus();
    }

    private void ApplyKind(DialogKind kind)
    {
        var iconKey = kind switch
        {
            DialogKind.Warning => "IconAlert",
            DialogKind.Error => "IconAlert",
            DialogKind.Success => "IconCheck",
            DialogKind.Question => "IconInfo",
            _ => "IconInfo"
        };

        if (TryFindResource(iconKey) is Geometry geometry)
        {
            IconPath.Data = geometry;
        }

        var softKey = kind == DialogKind.Warning ? "WarningSoftBrush" : "BrandSoftBrush";
        var strongKey = kind == DialogKind.Warning ? "WarningBrush" : "BrandBrush";

        if (TryFindResource(softKey) is Brush soft)
        {
            IconTile.Background = soft;
        }

        if (TryFindResource(strongKey) is Brush strong)
        {
            IconPath.Stroke = strong;
        }
    }

    private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        Accepted = true;
        DialogResult = true;
    }

    private void OnSecondaryClick(object sender, RoutedEventArgs e)
    {
        Accepted = false;
        DialogResult = false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Accepted = false;
            DialogResult = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            Accepted = true;
            DialogResult = true;
            e.Handled = true;
        }
    }
}
