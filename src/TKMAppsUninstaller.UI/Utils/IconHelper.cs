using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TKMAppsUninstaller.UI.Utils;

public static class IconHelper
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern uint ExtractIconEx(string szFileName, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;

    public static ImageSource? GetAppIcon(string? displayIcon, string? installLocation, string? uninstallString)
    {
        var key = $"{displayIcon}|{installLocation}|{uninstallString}";
        return Cache.GetOrAdd(key, _ => ResolveIcon(displayIcon, installLocation, uninstallString));
    }

    private static ImageSource? ResolveIcon(string? displayIcon, string? installLocation, string? uninstallString)
    {
        try
        {
            // 1. Try DisplayIcon
            var candidate = CleanIconCandidate(displayIcon);
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
            {
                var img = ExtractFromFile(candidate);
                if (img != null) return img;
            }

            // 2. If UWP app, search in InstallLocation/Assets
            if (!string.IsNullOrEmpty(installLocation) && Directory.Exists(installLocation))
            {
                var assetsDir = Path.Combine(installLocation, "Assets");
                if (Directory.Exists(assetsDir))
                {
                    var logo = FindUwpLogo(assetsDir);
                    if (logo != null) return logo;
                }

                var rootLogo = FindUwpLogo(installLocation);
                if (rootLogo != null) return rootLogo;

                // Look for main .exe in InstallLocation
                try
                {
                    var exes = Directory.GetFiles(installLocation, "*.exe", SearchOption.TopDirectoryOnly);
                    foreach (var exe in exes)
                    {
                        var name = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
                        if (name.Contains("unins") || name.Contains("setup") || name.Contains("helper"))
                            continue;

                        var img = ExtractFromFile(exe);
                        if (img != null) return img;
                    }
                }
                catch { }
            }

            // 3. Try UninstallString if it's an exe
            if (!string.IsNullOrEmpty(uninstallString))
            {
                var cleanUninstall = CleanIconCandidate(uninstallString);
                if (!string.IsNullOrEmpty(cleanUninstall) && File.Exists(cleanUninstall))
                {
                    var img = ExtractFromFile(cleanUninstall);
                    if (img != null) return img;
                }
            }
        }
        catch { }

        return null;
    }

    private static ImageSource? ExtractFromFile(string filePath)
    {
        try
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(filePath, UriKind.Absolute);
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 32;
                bitmap.DecodePixelHeight = 32;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }

            // Try ExtractIconEx for exe/dll/ico
            var largeIcons = new IntPtr[1];
            var count = ExtractIconEx(filePath, 0, largeIcons, null, 1);
            if (count > 0 && largeIcons[0] != IntPtr.Zero)
            {
                return ConvertHIcon(largeIcons[0]);
            }

            // Fallback: SHGetFileInfo
            var shinfo = new SHFILEINFO();
            var res = SHGetFileInfo(filePath, 0, ref shinfo, (uint)Marshal.SizeOf(shinfo), SHGFI_ICON | SHGFI_LARGEICON);
            if (res != IntPtr.Zero && shinfo.hIcon != IntPtr.Zero)
            {
                return ConvertHIcon(shinfo.hIcon);
            }
        }
        catch { }

        return null;
    }

    private static ImageSource? ConvertHIcon(IntPtr hIcon)
    {
        try
        {
            var bs = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
            bs.Freeze();
            return bs;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static string? CleanIconCandidate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        raw = Environment.ExpandEnvironmentVariables(raw).Trim().Trim('\"', ' ');

        var commaIdx = raw.LastIndexOf(',');
        if (commaIdx > 0 && commaIdx > raw.LastIndexOf('\\'))
        {
            var potentialPath = raw[..commaIdx].Trim('\"', ' ');
            if (File.Exists(potentialPath)) return potentialPath;
        }

        var match = Regex.Match(raw, @"^([a-zA-Z]:\\[^,]+?\.(exe|ico|png|dll))", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            return match.Groups[1].Value.Trim('\"');
        }

        return File.Exists(raw) ? raw : null;
    }

    private static ImageSource? FindUwpLogo(string dir)
    {
        try
        {
            var patterns = new[] { "*Logo*.png", "*Square44*.png", "*Square150*.png", "*AppList*.png", "*.png" };
            foreach (var pat in patterns)
            {
                var files = Directory.GetFiles(dir, pat);
                foreach (var file in files)
                {
                    var lower = file.ToLowerInvariant();
                    if (!lower.Contains("contrast-white") && !lower.Contains("contrast-black"))
                    {
                        var img = ExtractFromFile(file);
                        if (img != null) return img;
                    }
                }
            }
        }
        catch { }
        return null;
    }
}
