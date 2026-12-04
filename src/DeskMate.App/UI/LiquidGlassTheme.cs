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
            resources["PillBgBrush"] = CreateSolid(24, 255, 255, 255);
            resources["PillHoverBrush"] = CreateSolid(42, 255, 255, 255);
            resources["PillPressedBrush"] = CreateSolid(15, 255, 255, 255);
            resources["InputBgBrush"] = CreateSolid(168, 16, 22, 34);
            resources["InputBorderBrush"] = CreateSolid(88, 118, 146, 188);
            resources["DividerBrush"] = CreateSolid(34, 255, 255, 255);
            resources["SwitchTrackOffBrush"] = CreateSolid(88, 140, 158, 188);
            resources["CardBorderBrush"] = CreateSolid(64, 140, 168, 210);
            resources["TextPrimaryBrush"] = CreateSolid(255, 244, 247, 252);
            resources["TextSecondaryBrush"] = CreateSolid(255, 168, 182, 206);
            resources["AccentBrush"] = CreateSolid(255, 36, 128, 240);
            resources["AccentSoftBrush"] = CreateSolid(64, 24, 118, 232);
            resources["SuccessBrush"] = CreateSolid(255, 48, 209, 88);
            resources["DangerBrush"] = CreateSolid(255, 255, 92, 84);
            resources["CardSpecularBrush"] = CreateSurfaceRim(dark: true);
            resources["ControlBorderBrush"] = CreateControlRim(dark: true, hovered: false);
            resources["ControlHoverBorderBrush"] = CreateControlRim(dark: true, hovered: true);
            resources["SurfaceHighlightBrush"] = CreateSolid(0, 255, 255, 255);
            resources["AccentGradientBrush"] = CreateVerticalLinear(MediaColor.FromArgb(236, 32, 124, 236), MediaColor.FromArgb(242, 11, 94, 215));
            resources["PrimaryHoverBrush"] = CreateVerticalLinear(MediaColor.FromArgb(244, 52, 142, 250), MediaColor.FromArgb(248, 20, 108, 230));
            resources["PrimaryBorderBrush"] = CreateVerticalLinear(MediaColor.FromArgb(68, 255, 255, 255), MediaColor.FromArgb(20, 255, 255, 255));
        }
        else
        {
            resources["AppBgBrush"] = hasLiveNativeBackdrop
                ? CreateLinear(MediaColor.FromArgb(148, 226, 236, 250), MediaColor.FromArgb(174, 242, 248, 255))
                : CreateLinear(MediaColor.FromRgb(230, 239, 252), MediaColor.FromRgb(244, 248, 254));
            resources["SidebarBgBrush"] = CreateSolid(140, 252, 254, 255);
            resources["CardBgBrush"] = CreateSolid(hasLiveNativeBackdrop ? (byte)146 : (byte)220, 254, 255, 255);
            resources["SubtleTileBgBrush"] = CreateSolid(120, 222, 233, 248);
            resources["PillBgBrush"] = CreateSolid(168, 255, 255, 255);
            resources["PillHoverBrush"] = CreateSolid(218, 255, 255, 255);
            resources["PillPressedBrush"] = CreateSolid(140, 226, 237, 252);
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
            resources["CardSpecularBrush"] = CreateSurfaceRim(dark: false);
            resources["ControlBorderBrush"] = CreateControlRim(dark: false, hovered: false);
            resources["ControlHoverBorderBrush"] = CreateControlRim(dark: false, hovered: true);
            resources["SurfaceHighlightBrush"] = CreateSolid(0, 255, 255, 255);
            resources["AccentGradientBrush"] = CreateVerticalLinear(MediaColor.FromArgb(238, 28, 118, 232), MediaColor.FromArgb(246, 8, 82, 194));
            resources["PrimaryHoverBrush"] = CreateVerticalLinear(MediaColor.FromArgb(246, 44, 134, 245), MediaColor.FromArgb(250, 17, 98, 216));
            resources["PrimaryBorderBrush"] = CreateVerticalLinear(MediaColor.FromArgb(92, 255, 255, 255), MediaColor.FromArgb(28, 0, 0, 0));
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

    private static MediaBrush CreateVerticalLinear(MediaColor start, MediaColor end)
    {
        LinearGradientBrush brush = new(start, end, new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private static MediaBrush CreateSurfaceRim(bool dark)
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(0, 1)
        };
        if (dark)
        {
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(48, 255, 255, 255), 0.0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(22, 255, 255, 255), 0.35));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(15, 255, 255, 255), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(230, 255, 255, 255), 0.0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(115, 168, 192, 224), 0.38));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(88, 130, 158, 198), 1.0));
        }
        brush.Freeze();
        return brush;
    }

    private static MediaBrush CreateControlRim(bool dark, bool hovered)
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(0, 1)
        };
        if (dark)
        {
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(hovered ? (byte)76 : (byte)42, 255, 255, 255), 0.0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(hovered ? (byte)42 : (byte)26, 255, 255, 255), 0.5));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(hovered ? (byte)28 : (byte)18, 255, 255, 255), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(hovered ? (byte)245 : (byte)220, 255, 255, 255), 0.0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(hovered ? (byte)165 : (byte)125, 168, 190, 220), 0.5));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(hovered ? (byte)156 : (byte)102, 132, 156, 194), 1.0));
        }
        brush.Freeze();
        return brush;
    }
}
