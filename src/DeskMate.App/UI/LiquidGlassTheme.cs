using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DeskMate.Platform.Windows.Lifecycle;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;

namespace DeskMate.App.UI;

/// <summary>
/// Centralizes Apple iOS 26 / Windows 11 Liquid Glass palette generation, subtle meniscus sheen,
/// asymmetrical specular rim brushes, and DWM Acrylic backdrop attachment.
/// </summary>
internal static class LiquidGlassTheme
{
    public static void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        bool dark = DwmThemeHelper.IsWindowsDarkMode();
        ApplyPalette(window.Resources, dark, hasLiveNativeBackdrop: false);

        window.SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(window).Handle;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
            {
                target.BackgroundColor = MediaColor.FromArgb(0, 0, 0, 0);
            }

            bool nowDark = DwmThemeHelper.IsWindowsDarkMode();
            bool liveBlur = DwmThemeHelper.TryEnableLiquidGlassBackdrop(hwnd, nowDark, useAcrylic: true);
            ApplyPalette(window.Resources, nowDark, liveBlur);
        };
    }

    public static bool EnableWindowAcrylicComposition(Window window, bool dark)
    {
        ArgumentNullException.ThrowIfNull(window);

        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
        {
            return false;
        }

        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
        {
            target.BackgroundColor = MediaColor.FromArgb(0, 0, 0, 0);
        }

        return DwmThemeHelper.TryEnableLiquidGlassBackdrop(hwnd, dark, useAcrylic: true, suppressSystemBorder: true);
    }

    public static void ApplyPalette(ResourceDictionary resources, bool dark, bool hasLiveNativeBackdrop)
    {
        ArgumentNullException.ThrowIfNull(resources);

        if (dark)
        {
            // Deep obsidian optical tint so blurred wallpaper glows gently without milky fog glare.
            resources["AppBgBrush"] = hasLiveNativeBackdrop
                ? CreateLinear(MediaColor.FromArgb(142, 10, 14, 24), MediaColor.FromArgb(164, 14, 19, 32))
                : CreateLinear(MediaColor.FromRgb(14, 18, 28), MediaColor.FromRgb(20, 26, 40));
            resources["SidebarBgBrush"] = CreateSolid(92, 16, 22, 34);
            resources["CardBgBrush"] = CreateSolid(hasLiveNativeBackdrop ? (byte)86 : (byte)184, 18, 24, 38);
            resources["SubtleTileBgBrush"] = CreateSolid(104, 12, 17, 28);
            resources["PillBgBrush"] = CreateSolid(108, 30, 40, 58);
            resources["PillHoverBrush"] = CreateSolid(152, 46, 62, 88);
            resources["InputBgBrush"] = CreateSolid(168, 16, 22, 34);
            resources["InputBorderBrush"] = CreateSolid(88, 118, 146, 188);
            resources["DividerBrush"] = CreateSolid(38, 255, 255, 255);
            resources["SwitchTrackOffBrush"] = CreateSolid(96, 130, 148, 178);
            resources["CardBorderBrush"] = CreateSolid(72, 140, 168, 210);
            resources["TextPrimaryBrush"] = CreateSolid(255, 244, 247, 252);
            resources["TextSecondaryBrush"] = CreateSolid(255, 168, 182, 206);
            resources["AccentBrush"] = CreateSolid(255, 36, 128, 240);
            resources["AccentSoftBrush"] = CreateSolid(68, 24, 118, 232);
            resources["SuccessBrush"] = CreateSolid(255, 48, 209, 88);
            resources["DangerBrush"] = CreateSolid(255, 255, 92, 84);
            resources["CardSpecularBrush"] = CreateSpecularRim(dark: true);
            resources["SurfaceHighlightBrush"] = CreateSurfaceHighlight(dark: true);
            resources["AccentGradientBrush"] = CreateLinear(MediaColor.FromArgb(228, 26, 116, 232), MediaColor.FromArgb(236, 10, 82, 194));
        }
        else
        {
            resources["AppBgBrush"] = hasLiveNativeBackdrop
                ? CreateLinear(MediaColor.FromArgb(148, 226, 236, 250), MediaColor.FromArgb(174, 242, 248, 255))
                : CreateLinear(MediaColor.FromRgb(230, 239, 252), MediaColor.FromRgb(244, 248, 254));
            resources["SidebarBgBrush"] = CreateSolid(140, 252, 254, 255);
            resources["CardBgBrush"] = CreateSolid(hasLiveNativeBackdrop ? (byte)146 : (byte)220, 254, 255, 255);
            resources["SubtleTileBgBrush"] = CreateSolid(120, 222, 233, 248);
            resources["PillBgBrush"] = CreateSolid(148, 255, 255, 255);
            resources["PillHoverBrush"] = CreateSolid(204, 230, 241, 255);
            resources["InputBgBrush"] = CreateSolid(216, 255, 255, 255);
            resources["InputBorderBrush"] = CreateSolid(86, 124, 152, 190);
            resources["DividerBrush"] = CreateSolid(28, 15, 23, 42);
            resources["SwitchTrackOffBrush"] = CreateSolid(78, 71, 85, 105);
            resources["CardBorderBrush"] = CreateSolid(112, 160, 186, 220);
            resources["TextPrimaryBrush"] = CreateSolid(255, 15, 23, 42);
            resources["TextSecondaryBrush"] = CreateSolid(255, 71, 85, 105);
            resources["AccentBrush"] = CreateSolid(255, 11, 94, 215);
            resources["AccentSoftBrush"] = CreateSolid(38, 11, 94, 215);
            resources["SuccessBrush"] = CreateSolid(255, 31, 157, 72);
            resources["DangerBrush"] = CreateSolid(255, 220, 38, 38);
            resources["CardSpecularBrush"] = CreateSpecularRim(dark: false);
            resources["SurfaceHighlightBrush"] = CreateSurfaceHighlight(dark: false);
            resources["AccentGradientBrush"] = CreateLinear(MediaColor.FromArgb(236, 25, 115, 232), MediaColor.FromArgb(245, 7, 76, 182));
        }
    }

    private static SolidColorBrush CreateSolid(byte a, byte r, byte g, byte b)
    {
        SolidColorBrush brush = new(MediaColor.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static MediaBrush CreateLinear(MediaColor start, MediaColor end)
    {
        LinearGradientBrush brush = new(start, end, new System.Windows.Point(0, 0), new System.Windows.Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static MediaBrush CreateSpecularRim(bool dark)
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(1, 1)
        };
        if (dark)
        {
            // Razor-thin liquid lens catchlight on top-left corner fading sharply into faint smoked glass edges.
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(118, 255, 255, 255), 0.0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(30, 255, 255, 255), 0.22));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(16, 130, 170, 235), 0.78));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(52, 160, 200, 255), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(228, 255, 255, 255), 0.0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(88, 255, 255, 255), 0.22));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(46, 148, 178, 224), 0.78));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(132, 255, 255, 255), 1.0));
        }
        brush.Freeze();
        return brush;
    }

    private static MediaBrush CreateSurfaceHighlight(bool dark)
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(dark ? (byte)28 : (byte)54, 255, 255, 255), 0.0));
        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(dark ? (byte)4 : (byte)8, 255, 255, 255), 0.24));
        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, 255, 255, 255), 1.0));
        brush.Freeze();
        return brush;
    }
}
