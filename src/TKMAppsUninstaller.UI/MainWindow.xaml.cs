using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Navigation;
using TKMAppsUninstaller.UI.Services;
using TKMAppsUninstaller.UI.ViewModels;

namespace TKMAppsUninstaller.UI;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) => ApplyTitleBarTheme();
        Loaded += (_, _) => ApplyTitleBarTheme();

        if (DataContext is MainViewModel viewModel)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsDarkTheme))
        {
            ApplyTitleBarTheme();
        }
    }

    private void ApplyTitleBarTheme()
    {
        if (DataContext is MainViewModel viewModel)
        {
            TitleBarTheme.Apply(this, viewModel.IsDarkTheme);
        }
    }

    private void OnRowMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.Placement = PlacementMode.Bottom;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void OnKofiNavigate(object sender, RequestNavigateEventArgs e)
    {
        if (e.Uri.Scheme is not ("http" or "https"))
        {
            e.Handled = true;
            return;
        }

        // Usa a associação de URLs do Windows para encaminhar ao navegador
        // padrão, sem manter um processo intermediário ligado ao aplicativo.
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{e.Uri.AbsoluteUri}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
        e.Handled = true;
    }

}
