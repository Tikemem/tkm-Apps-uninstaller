using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace TKMAppsUninstaller.UI.Services;

/// <summary>
/// Paints the native Windows title bar (caption) with the colors of the active theme,
/// so the window frame blends with the application chrome instead of staying white.
/// Uses DWM attributes available on Windows 10 2004+ (dark mode) and Windows 11 (exact colors).
/// </summary>
internal static class TitleBarTheme
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window, bool isDark)
    {
        if (window == null)
        {
            return;
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var darkMode = isDark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int)) != 0)
        {
            // Windows 10 builds before 2004 used attribute 19.
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref darkMode, sizeof(int));
        }

        SetColor(hwnd, DwmwaCaptionColor, ResolveColor("ChromeBgBrush", isDark ? "#22262A" : "#E8EAED"));
        SetColor(hwnd, DwmwaTextColor, ResolveColor("TextPrimaryBrush", isDark ? "#F2F4F5" : "#1F2327"));
        SetColor(hwnd, DwmwaBorderColor, ResolveColor("ChromeBorderBrush", isDark ? "#2F3439" : "#DEE1E4"));
    }

    private static void SetColor(IntPtr hwnd, int attribute, Color color)
    {
        // DWM expects a COLORREF: 0x00BBGGRR
        var colorRef = color.R | (color.G << 8) | (color.B << 16);
        DwmSetWindowAttribute(hwnd, attribute, ref colorRef, sizeof(int));
    }

    private static Color ResolveColor(string resourceKey, string fallback)
    {
        if (Application.Current != null &&
            Application.Current.Resources[resourceKey] is SolidColorBrush brush)
        {
            return brush.Color;
        }

        return (Color)ColorConverter.ConvertFromString(fallback);
    }
}
