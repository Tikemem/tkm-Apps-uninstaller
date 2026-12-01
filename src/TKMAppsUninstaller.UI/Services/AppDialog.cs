using System.Windows;
using TKMAppsUninstaller.UI.Views;

namespace TKMAppsUninstaller.UI.Services;

public enum DialogKind
{
    Info,
    Success,
    Warning,
    Error,
    Question
}

/// <summary>
/// Themed replacement for the native MessageBox, so confirmations and notices
/// follow the light / dark identity of the application.
/// </summary>
public static class AppDialog
{
    public static bool Confirm(
        string title,
        string message,
        string acceptText = "Confirmar",
        string cancelText = "Cancelar",
        DialogKind kind = DialogKind.Question)
    {
        return Show(title, message, kind, acceptText, cancelText);
    }

    public static void Info(string title, string message, string okText = "OK")
    {
        Show(title, message, DialogKind.Info, okText, null);
    }

    public static void Success(string title, string message, string okText = "OK")
    {
        Show(title, message, DialogKind.Success, okText, null);
    }

    public static void Warning(string title, string message, string okText = "Entendi")
    {
        Show(title, message, DialogKind.Warning, okText, null);
    }

    public static void Error(string title, string message, string okText = "Fechar")
    {
        Show(title, message, DialogKind.Error, okText, null);
    }

    private static bool Show(string title, string message, DialogKind kind, string primaryText, string? secondaryText)
    {
        var dialog = new AppDialogWindow(title, message, kind, primaryText, secondaryText);

        var owner = Application.Current?.MainWindow;
        if (owner != null && owner.IsVisible && !ReferenceEquals(owner, dialog))
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true;
    }
}
