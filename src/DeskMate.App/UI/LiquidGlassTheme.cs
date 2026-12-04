using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DeskMate.Platform.Windows.Lifecycle;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;

namespace DeskMate.App.UI;

/// <summary>
/// Centralizes iOS 26 / Windows 11 Liquid Glass palette generation, specular rim brushes,
/// and DWM Acrylic native blur backdrop attachment across all DeskMate WPF windows.
/// </summary>
internal static class LiquidGlassTheme
{
    /// <summary>
    /// Attaches DWM Liquid Glass Acrylic backdrop, corner rounding, and live theme overrides to a WPF window
    /// safely after <c>InitializeComponent()</c>.
    /// </summary>
    public static void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        bool dark = DwmThemeHelper.IsWindowsDarkMode();
        ApplyPalette(window.Resources, dark, hasLiveNativeBackdrop: false);

        window.SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(window).Handle;
            bool nowDark = DwmThemeHelper.IsWindowsDarkMode();
            bool liveBlur = DwmThemeHelper.TryEnableLiquidGlassBackdrop(hwnd, nowDark, useAcrylic: true);
            ApplyPalette(window.Resources, nowDark, liveBlur);
        };
    }

    /// <summary>
    /// Applies cohesive Dark or Light Liquid Glass brushes to an existing <see cref="ResourceDictionary"/>.
    /// When <paramref name="hasLiveNativeBackdrop"/> is true, outer window veils drop opacity so real desktop wallpaper blurs through cleanly.
    /// </summary>
    public static void ApplyPalette(ResourceDictionary resources, bool dark, bool hasLiveNativeBackdrop)
    {
        ArgumentNullException.ThrowIfNull(resources);

        if (dark)
        {
            resources["AppBgBrush"] = hasLiveNativeBackdrop
                ? CreateLinear(MediaColor.FromArgb(156, 16, 21, 34), MediaColor.FromArgb(182, 22, 28, 44))
                : CreateLinear(MediaColor.FromRgb(16, 21, 34), MediaColor.FromRgb(25, 33, 52));
            resources["SidebarBgBrush"] = CreateSolid(108, 28, 35, 50);
            resources["CardBgBrush"] = CreateSolid(hasLiveNativeBackdrop ? (byte)112 : (byte)196, 33, 41, 58);
            resources["SubtleTileBgBrush"] = CreateSolid(128, 24, 30, 44);
            resources["PillBgBrush"] = CreateSolid(126, 46, 56, 78);
            resources["PillHoverBrush"] = CreateSolid(172, 66, 82, 114);
            resources["InputBgBrush"] = CreateSolid(180, 26, 33, 48);
            resources["InputBorderBrush"] = CreateSolid(115, 116, 138, 178);
            resources["DividerBrush"] = CreateSolid(48, 255, 255, 255);
            resources["SwitchTrackOffBrush"] = CreateSolid(98, 148, 163, 194);
            resources["CardBorderBrush"] = CreateSolid(108, 108, 128, 166);
            resources["TextPrimaryBrush"] = CreateSolid(255, 244, 247, 252);
            resources["TextSecondaryBrush"] = CreateSolid(255, 166, 180, 204);
            resources["AccentBrush"] = CreateSolid(255, 10, 132, 255);
            resources["AccentSoftBrush"] = CreateSolid(78, 10, 132, 255);
            resources["SuccessBrush"] = CreateSolid(255, 48, 209, 88);
            resources["DangerBrush"] = CreateSolid(255, 255, 69, 58);
            resources["CardSpecularBrush"] = CreateSpecularRim(dark: true);
            resources["SurfaceHighlightBrush"] = CreateSurfaceHighlight(dark: true);
            resources["AccentGradientBrush"] = CreateLinear(MediaColor.FromRgb(56, 166, 255), MediaColor.FromRgb(0, 114, 245));
        }
        else
        {
            resources["AppBgBrush"] = hasLiveNativeBackdrop
                ? CreateLinear(MediaColor.FromArgb(168, 232, 242, 255), MediaColor.FromArgb(196, 246, 250, 255))
                : CreateLinear(MediaColor.FromRgb(234, 242, 253), MediaColor.FromRgb(246, 250, 255));
            resources["SidebarBgBrush"] = CreateSolid(168, 255, 255, 255);
            resources["CardBgBrush"] = CreateSolid(hasLiveNativeBackdrop ? (byte)176 : (byte)228, 255, 255, 255);
            resources["SubtleTileBgBrush"] = CreateSolid(135, 230, 239, 252);
            resources["PillBgBrush"] = CreateSolid(172, 255, 255, 255);
            resources["PillHoverBrush"] = CreateSolid(224, 236, 245, 255);
            resources["InputBgBrush"] = CreateSolid(224, 255, 255, 255);
            resources["InputBorderBrush"] = CreateSolid(95, 138, 162, 198);
            resources["DividerBrush"] = CreateSolid(36, 15, 23, 42);
            resources["SwitchTrackOffBrush"] = CreateSolid(76, 71, 85, 105);
            resources["CardBorderBrush"] = CreateSolid(128, 180, 200, 228);
            resources["TextPrimaryBrush"] = CreateSolid(255, 15, 23, 42);
            resources["TextSecondaryBrush"] = CreateSolid(255, 82, 96, 116);
            resources["AccentBrush"] = CreateSolid(255, 0, 122, 255);
            resources["AccentSoftBrush"] = CreateSolid(42, 0, 122, 255);
            resources["SuccessBrush"] = CreateSolid(255, 36, 180, 80);
            resources["DangerBrush"] = CreateSolid(255, 239, 68, 68);
            resources["CardSpecularBrush"] = CreateSpecularRim(dark: false);
            resources["SurfaceHighlightBrush"] = CreateSurfaceHighlight(dark: false);
            resources["AccentGradientBrush"] = CreateLinear(MediaColor.FromRgb(58, 165, 255), MediaColor.FromRgb(0, 110, 240));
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
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(104, 255, 255, 255), 0.0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(42, 255, 255, 255), 0.28));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(22, 136, 178, 255), 0.72));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(62, 148, 194, 255), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(236, 255, 255, 255), 0.0));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(118, 255, 255, 255), 0.28));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(64, 164, 192, 232), 0.72));
            brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(148, 255, 255, 255), 1.0));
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
        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(dark ? (byte)36 : (byte)76, 255, 255, 255), 0.0));
        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(dark ? (byte)8 : (byte)14, 255, 255, 255), 0.45));
        brush.GradientStops.Add(new GradientStop(MediaColor.FromArgb(0, 255, 255, 255), 1.0));
        brush.Freeze();
        return brush;
    }
}
