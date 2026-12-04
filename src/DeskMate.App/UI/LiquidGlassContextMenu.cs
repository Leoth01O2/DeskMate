using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using DeskMate.App.Host;
using DeskMate.App.Localization;
using DeskMate.Core.Engine;
using DeskMate.Core.Models;
using DeskMate.Platform.Windows.Lifecycle;
using DeskMate.Platform.Windows.Rendering;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaImage = System.Windows.Controls.Image;
using WpfButton = System.Windows.Controls.Button;

namespace DeskMate.App.UI;

/// <summary>
/// Floating iOS 26 Control-Center style Liquid Glass menu with real Windows 11 DWM Acrylic blur,
/// specular rim lighting, quick toggle pill tiles, and cascading glass submenus shared between
/// pet right-click and system tray icon right-click.
/// </summary>
internal sealed class LiquidGlassContextMenu : Window, IDisposable
{
    private const double MenuWidthDip = 306.0;
    private const double SubmenuWidthDip = 252.0;

    private const string IconCompass = "M12,2 C6.48,2 2,6.48 2,12 C2,17.52 6.48,22 12,22 C17.52,22 22,17.52 22,12 C22,6.48 17.52,2 12,2 Z M14.1,14.1 L7.5,16.5 L9.9,9.9 L16.5,7.5 Z";
    private const string IconPin = "M16,12 V4 H17 V2 H7 V4 H8 V12 L6,14 V16 H11.2 V22 H12.8 V16 H18 V14 L16,12 Z";
    private const string IconEye = "M12,4.5 C7,4.5 2.73,7.61 1,12 C2.73,16.39 7,19.5 12,19.5 C17,19.5 21.27,16.39 23,12 C21.27,7.61 17,4.5 12,4.5 Z M12,17 C9.24,17 7,14.76 7,12 C7,9.24 9.24,7 12,7 C14.76,7 17,9.24 17,12 C17,14.76 14.76,17 12,17 Z M12,9.5 C10.62,9.5 9.5,10.62 9.5,12 C9.5,13.38 10.62,14.5 12,14.5 C13.38,14.5 14.5,13.38 14.5,12 C14.5,10.62 13.38,9.5 12,9.5 Z";
    private const string IconCursor = "M5,2 L19,12.5 L12.5,13.5 L15.5,20.5 L13.2,21.5 L10.2,14.5 L5,19 Z";
    private const string IconMusic = "M12,3 V13.55 C11.41,13.21 10.73,13 10,13 C7.79,13 6,14.79 6,17 C6,19.21 7.79,21 10,21 C12.21,21 14,19.21 14,17 V7 H18 V3 H12 Z";
    private const string IconPerson = "M12,12 C14.21,12 16,10.21 16,8 C16,5.79 14.21,4 12,4 C9.79,4 8,5.79 8,8 C8,10.21 9.79,12 12,12 Z M12,14 C9.33,14 4,15.34 4,18 V20 H20 V18 C20,15.34 14.67,14 12,14 Z";
    private const string IconSquad = "M16,11 C17.66,11 18.99,9.66 18.99,8 C18.99,6.34 17.66,5 16,5 C14.34,5 13,6.34 13,8 C13,9.66 14.34,11 16,11 Z M8,11 C9.66,11 10.99,9.66 10.99,8 C10.99,6.34 9.66,5 8,5 C6.34,5 5,6.34 5,8 C5,9.66 6.34,11 8,11 Z M8,13 C5.67,13 1,14.17 1,16.5 V19 H15 V16.5 C15,14.17 10.33,13 8,13 Z M16,13 C15.71,13 15.38,13.02 15.03,13.05 C16.19,13.89 17,15.02 17,16.5 V19 H23 V16.5 C23,14.17 18.33,13 16,13 Z";
    private const string IconClock = "M12,2 C6.5,2 2,6.5 2,12 C2,17.5 6.5,22 12,22 C17.5,22 22,17.5 22,12 C22,6.5 17.5,2 12,2 Z M12,20 C7.59,20 4,16.41 4,12 C4,7.59 7.59,4 12,4 C16.41,4 20,7.59 20,12 C20,16.41 16.41,20 12,20 Z M12.5,7 H11 V13 L16.2,16.2 L17,14.9 L12.5,12.2 V7 Z";
    private const string IconBolt = "M11,21 L12,14 H7 L13,3 L12,10 H17 L11,21 Z";
    private const string IconCoffee = "M20,3 H4 V13 C4,15.21 5.79,17 8,17 H14 C16.21,17 18,15.21 18,13 V10 H20 C21.1,10 22,9.1 22,8 V5 C22,3.9 21.1,3 20,3 Z M20,8 H18 V5 H20 V8 Z M4,19 H20 V21 H4 V19 Z";
    private const string IconSummon = "M12,8 C9.79,8 8,9.79 8,12 C8,14.21 9.79,16 12,16 C14.21,16 16,14.21 16,12 C16,9.79 14.21,8 12,8 Z M20.94,11 C20.48,6.83 17.17,3.52 13,3.06 V1 H11 V3.06 C6.83,3.52 3.52,6.83 3.06,11 H1 V13 H3.06 C3.52,17.17 6.83,20.48 11,20.94 V23 H13 V20.94 C17.17,20.48 20.48,17.17 20.94,13 H23 V11 H20.94 Z M12,19 C8.13,19 5,15.87 5,12 C5,8.13 8.13,5 12,5 C15.87,5 19,8.13 19,12 C19,15.87 15.87,19 12,19 Z";
    private const string IconGear = "M19.14,12.94 C19.18,12.64 19.2,12.33 19.2,12 C19.2,11.68 19.18,11.36 19.13,11.06 L21.16,9.48 C21.34,9.34 21.39,9.07 21.28,8.87 L19.36,5.55 C19.24,5.33 18.99,5.26 18.77,5.33 L16.38,6.29 C15.88,5.91 15.35,5.59 14.76,5.35 L14.4,2.81 C14.36,2.57 14.16,2.4 13.92,2.4 H10.08 C9.84,2.4 9.64,2.57 9.6,2.81 L9.24,5.35 C8.65,5.59 8.12,5.92 7.63,6.29 L5.24,5.33 C5.02,5.25 4.77,5.33 4.65,5.55 L2.74,8.87 C2.62,9.08 2.66,9.34 2.86,9.48 L4.89,11.06 C4.84,11.36 4.8,11.69 4.8,12 C4.8,12.31 4.82,12.64 4.87,12.94 L2.84,14.52 C2.66,14.66 2.61,14.93 2.72,15.13 L4.64,18.45 C4.76,18.67 5.01,18.74 5.23,18.67 L7.62,17.71 C8.12,18.09 8.65,18.41 9.24,18.65 L9.6,21.19 C9.64,21.43 9.84,21.6 10.08,21.6 H13.92 C14.16,21.6 14.36,21.43 14.4,21.19 L14.76,18.65 C15.35,18.41 15.88,18.09 16.37,17.71 L18.76,18.67 C18.98,18.75 19.23,18.67 19.35,18.45 L21.27,15.13 C21.39,14.91 21.34,14.66 21.15,14.52 L19.14,12.94 Z M12,15.6 C10.02,15.6 8.4,13.98 8.4,12 C8.4,10.02 10.02,8.4 12,8.4 C13.98,8.4 15.6,10.02 15.6,12 C15.6,13.98 13.98,15.6 12,15.6 Z";

    private readonly PetRuntimeHost _host;
    private readonly Action _openSettingsAction;
    private readonly Action _openQuickReminderAction;
    private readonly Action _exitAction;
    private readonly Dictionary<string, BitmapImage> _avatarCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Border _shellBorder;
    private readonly StackPanel _rootStack;
    private readonly GlassSubmenuWindow _submenu;

    private int _activeSubmenuIndex = -1;
    private bool _hasShownOnce;
    private bool _isDarkTheme;
    private bool _disposed;

    public LiquidGlassContextMenu(
        PetRuntimeHost host,
        Action openSettingsAction,
        Action openQuickReminderAction,
        Action exitAction)
    {
        _host = host;
        _openSettingsAction = openSettingsAction;
        _openQuickReminderAction = openQuickReminderAction;
        _exitAction = exitAction;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Width = MenuWidthDip;
        Background = new SolidColorBrush(MediaColor.FromArgb(1, 0, 0, 0));

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(12),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DeskMate.App;component/UI/LiquidGlassResources.xaml", UriKind.RelativeOrAbsolute)
        });

        _rootStack = new StackPanel
        {
            RenderTransform = new TranslateTransform(0, 0)
        };
        _shellBorder = new Border
        {
            Width = MenuWidthDip,
            Padding = new Thickness(11),
            CornerRadius = new CornerRadius(8),
            Child = _rootStack
        };
        Content = _shellBorder;

        _submenu = new GlassSubmenuWindow(OnDeactivateCheckRequested);

        SourceInitialized += (_, _) =>
        {
            _isDarkTheme = DwmThemeHelper.IsWindowsDarkMode();
            bool liveBlur = LiquidGlassTheme.EnableWindowAcrylicComposition(this, _isDarkTheme);
            ApplySurfacePalette(_isDarkTheme, liveBlur);
        };

        Deactivated += (_, _) => OnDeactivateCheckRequested();
        PreviewKeyDown += OnMenuKeyDown;
        Closing += OnMenuClosing;

        ApplySurfacePalette(DwmThemeHelper.IsWindowsDarkMode(), hasLiveBackdrop: false);
    }

    public void RefreshTheme()
    {
        if (_disposed)
        {
            return;
        }

        _isDarkTheme = DwmThemeHelper.IsWindowsDarkMode();
        bool liveBlur = LiquidGlassTheme.EnableWindowAcrylicComposition(this, _isDarkTheme);
        ApplySurfacePalette(_isDarkTheme, liveBlur);
        _submenu.SyncTheme(_isDarkTheme);
    }

    /// <summary>Rebuilds and measures the floating glass shell without showing the native window (used by STA smoke tests).</summary>
    public System.Windows.Size BuildForLayoutVerification()
    {
        ApplySurfacePalette(DwmThemeHelper.IsWindowsDarkMode(), hasLiveBackdrop: false);
        RebuildMainContent();
        _shellBorder.Measure(new System.Windows.Size(MenuWidthDip, double.PositiveInfinity));
        _shellBorder.Arrange(new System.Windows.Rect(0, 0, _shellBorder.DesiredSize.Width, _shellBorder.DesiredSize.Height));
        return _shellBorder.DesiredSize;
    }

    public void ShowAtScreenPoint(int physicalX, int physicalY)
    {
        if (_disposed)
        {
            return;
        }

        _activeSubmenuIndex = -1;
        _submenu.HideSubmenu();

        RefreshTheme();
        RebuildMainContent();

        MonitorDescriptor monitor = _host.GetMonitorAt(physicalX, physicalY);
        double estDpi = Math.Max(1.0, monitor.DpiScale);

        if (!_hasShownOnce)
        {
            // Keep Window.Opacity at 1.0 always so DWM DWMSBT_TRANSIENTWINDOW Acrylic blur never falls back to layered flat slate!
            Left = physicalX / estDpi;
            Top = physicalY / estDpi;
            Show();
            _hasShownOnce = true;
        }
        else
        {
            Left = physicalX / estDpi;
            Top = physicalY / estDpi;
            if (!IsVisible)
            {
                Show();
            }
        }

        UpdateLayout();
        PlaceInsideMonitorWorkArea(physicalX, physicalY, monitor);
        _submenu.Owner ??= this;

        nint hwnd = new WindowInteropHelper(this).Handle;
        DwmThemeHelper.BringToForeground(hwnd);
        Activate();
        PlayRevealAnimation();
    }

    public void HideMenu()
    {
        _activeSubmenuIndex = -1;
        _submenu.HideSubmenu();
        if (IsVisible)
        {
            Hide();
        }
    }

    private void ApplySurfacePalette(bool dark, bool hasLiveBackdrop)
    {
        LiquidGlassTheme.ApplyPalette(Resources, dark, hasLiveBackdrop);
        _shellBorder.Background = (MediaBrush)Resources["AppBgBrush"];
        _shellBorder.BorderBrush = (MediaBrush)Resources["CardSpecularBrush"];
        _shellBorder.BorderThickness = new Thickness(1);
    }

    private void RebuildMainContent()
    {
        _rootStack.Children.Clear();

        AppSettings settings = _host.Settings;
        AppLanguage lang = settings.Language;
        CharacterPackDescriptor active = _host.ActiveCharacter;
        IReadOnlyList<SquadMemberSnapshot> squad = _host.GetSquadMembers();
        FocusTimerSnapshot focusSnap = _host.GetFocusSnapshot();

        // 1. Pet Identity Hero Capsule Card
        _rootStack.Children.Add(BuildHeroHeaderCard(active, settings, squad, focusSnap, lang));

        // 2. 2x2 iOS Control Center Live Quick-Toggle Grid
        UniformGrid toggleGrid = new()
        {
            Columns = 2,
            Rows = 2,
            Margin = new Thickness(0, 8, 0, 8)
        };

        bool isFree = settings.MovementMode == MovementMode.FreeRoam;
        toggleGrid.Children.Add(BuildQuickTile(
            iconPath: isFree ? IconCompass : IconPin,
            label: Localizer.Get(lang, isFree ? "TileModeFree" : "TileModePinned"),
            isActive: isFree,
            margin: new Thickness(0, 0, 4, 4),
            onClick: () =>
            {
                MovementMode next = _host.Settings.MovementMode == MovementMode.FreeRoam
                    ? MovementMode.Pinned
                    : MovementMode.FreeRoam;
                _host.SetMovementMode(next);
                RebuildAndRelayoutInPlace();
            }));

        toggleGrid.Children.Add(BuildQuickTile(
            iconPath: IconEye,
            label: Localizer.Get(lang, "TileClickThrough"),
            isActive: settings.ClickThrough,
            margin: new Thickness(4, 0, 0, 4),
            onClick: () =>
            {
                _host.SetClickThrough(!_host.Settings.ClickThrough);
                RebuildAndRelayoutInPlace();
            }));

        toggleGrid.Children.Add(BuildQuickTile(
            iconPath: IconCursor,
            label: Localizer.Get(lang, "TileCursorControl"),
            isActive: settings.EnableCursorControl,
            margin: new Thickness(0, 4, 4, 0),
            onClick: () =>
            {
                _host.SetCursorControlEnabled(!_host.Settings.EnableCursorControl);
                RebuildAndRelayoutInPlace();
            }));

        toggleGrid.Children.Add(BuildQuickTile(
            iconPath: IconMusic,
            label: Localizer.Get(lang, "TileAudioVibe"),
            isActive: settings.EnableAudioVibe,
            margin: new Thickness(4, 4, 0, 0),
            onClick: () =>
            {
                _host.SetAudioVibeEnabled(!_host.Settings.EnableAudioVibe);
                RebuildAndRelayoutInPlace();
            }));

        _rootStack.Children.Add(toggleGrid);
        _rootStack.Children.Add(BuildDivider());

        // 3. Cascading Submenu Rows & Tactile Toggle Rows
        _rootStack.Children.Add(BuildSubmenuRow(
            submenuIndex: 0,
            iconPath: IconPerson,
            title: Localizer.Get(lang, "TrayCharacter"),
            badgeText: active.Manifest.Name,
            populateSubmenu: PopulateCharacterSubmenu));

        string squadBadge = squad.Count > 1 ? $"{squad.Count}/{AppSettings.MaxTotalPets}" : string.Empty;
        _rootStack.Children.Add(BuildSubmenuRow(
            submenuIndex: 1,
            iconPath: IconSquad,
            title: Localizer.Get(lang, "TraySquadMenu"),
            badgeText: squadBadge,
            populateSubmenu: PopulateSquadSubmenu));

        string focusBadge = string.Empty;
        if (focusSnap.IsActive)
        {
            TimeSpan rem = TimeSpan.FromSeconds(focusSnap.RemainingSeconds);
            focusBadge = $"{rem:mm\\:ss}";
        }
        _rootStack.Children.Add(BuildSubmenuRow(
            submenuIndex: 2,
            iconPath: IconClock,
            title: Localizer.Get(lang, "TrayFocusMenu"),
            badgeText: focusBadge,
            populateSubmenu: PopulateFocusSubmenu));

        _rootStack.Children.Add(BuildToggleRow(
            iconPath: IconBolt,
            title: Localizer.Get(lang, "TrayCursorPlay"),
            isActive: settings.EnableCursorPlay,
            extraPillText: null,
            onExtraPillClick: null,
            onRowClick: () =>
            {
                _host.SetCursorPlayEnabled(!_host.Settings.EnableCursorPlay);
                RebuildAndRelayoutInPlace();
            }));

        _rootStack.Children.Add(BuildToggleRow(
            iconPath: IconCoffee,
            title: $"{Localizer.Get(lang, "TrayBreakEnabled")} ({settings.BreakIntervalMinutes}m)",
            isActive: settings.BreakReminderEnabled,
            extraPillText: Localizer.Get(lang, "MenuBtnTest"),
            onExtraPillClick: () =>
            {
                HideMenu();
                _host.TriggerBreakReminderNow();
            },
            onRowClick: () =>
            {
                _host.SetBreakReminderEnabled(!_host.Settings.BreakReminderEnabled);
                RebuildAndRelayoutInPlace();
            }));

        _rootStack.Children.Add(BuildDivider());

        // 4. Footer Capsule Actions (Control Center + Exit)
        Grid footer = new() { Margin = new Thickness(0, 6, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel settingsLabel = new()
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        settingsLabel.Children.Add(CreateVectorIcon(IconGear, System.Windows.Media.Brushes.White, 13));
        settingsLabel.Children.Add(new TextBlock
        {
            Text = Localizer.Get(lang, "MenuBtnSettings"),
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        WpfButton settingsBtn = new()
        {
            Content = settingsLabel,
            Style = (Style)Resources["PrimaryButtonStyle"],
            Padding = new Thickness(12, 8, 12, 8),
            FontSize = 12.5
        };
        settingsBtn.Click += (_, _) =>
        {
            HideMenu();
            _openSettingsAction();
        };
        Grid.SetColumn(settingsBtn, 0);
        footer.Children.Add(settingsBtn);

        WpfButton exitBtn = new()
        {
            Content = Localizer.Get(lang, "MenuBtnExit"),
            Style = (Style)Resources["SecondaryButtonStyle"],
            Foreground = (MediaBrush)Resources["DangerBrush"],
            Padding = new Thickness(14, 8, 14, 8),
            FontSize = 12.5
        };
        exitBtn.Click += (_, _) =>
        {
            HideMenu();
            _exitAction();
        };
        Grid.SetColumn(exitBtn, 2);
        footer.Children.Add(exitBtn);

        _rootStack.Children.Add(footer);
    }

    private Border BuildHeroHeaderCard(
        CharacterPackDescriptor active,
        AppSettings settings,
        IReadOnlyList<SquadMemberSnapshot> squad,
        FocusTimerSnapshot focusSnap,
        AppLanguage lang)
    {
        Border card = new()
        {
            Background = (MediaBrush)Resources["CardBgBrush"],
            BorderBrush = (MediaBrush)Resources["CardSpecularBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(10, 9, 10, 9)
        };

        Grid row = new();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Border avatarChip = new()
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(11),
            Background = (MediaBrush)Resources["SubtleTileBgBrush"],
            BorderBrush = (MediaBrush)Resources["ControlBorderBrush"],
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 0)
        };
        if (GetOrLoadAvatar(active) is BitmapImage bmp)
        {
            avatarChip.Child = new MediaImage
            {
                Source = bmp,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(3)
            };
        }
        Grid.SetColumn(avatarChip, 0);
        row.Children.Add(avatarChip);

        StackPanel meta = new() { VerticalAlignment = VerticalAlignment.Center };
        meta.Children.Add(new TextBlock
        {
            Text = active.Manifest.Name,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (MediaBrush)Resources["TextPrimaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        string statusLine = settings.MovementMode == MovementMode.Pinned
            ? Localizer.Get(lang, "TileModePinned")
            : Localizer.Get(lang, "TileModeFree");
        if (squad.Count > 1)
        {
            statusLine += $" • {squad.Count} pets";
        }
        if (focusSnap.IsActive)
        {
            TimeSpan rem = TimeSpan.FromSeconds(focusSnap.RemainingSeconds);
            statusLine += $" • {rem:mm\\:ss}";
        }

        meta.Children.Add(new TextBlock
        {
            Text = statusLine,
            FontSize = 11.2,
            Foreground = (MediaBrush)Resources["TextSecondaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(meta, 1);
        row.Children.Add(meta);

        StackPanel summonContent = new()
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        summonContent.Children.Add(CreateVectorIcon(IconSummon, (MediaBrush)Resources["TextPrimaryBrush"], 12));
        summonContent.Children.Add(new TextBlock
        {
            Text = Localizer.Get(lang, "TileSummonShort"),
            Margin = new Thickness(5, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        WpfButton summonBtn = new()
        {
            Content = summonContent,
            Style = (Style)Resources["SecondaryButtonStyle"],
            Padding = new Thickness(9, 5, 9, 5),
            FontSize = 11.5,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        summonBtn.Click += (_, _) =>
        {
            HideMenu();
            _host.SummonToCenter();
        };
        Grid.SetColumn(summonBtn, 2);
        row.Children.Add(summonBtn);

        card.Child = row;
        return card;
    }

    private Border BuildQuickTile(string iconPath, string label, bool isActive, Thickness margin, Action onClick)
    {
        Border tile = new()
        {
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = margin,
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = (MediaBrush)Resources[isActive ? "AccentGradientBrush" : "CardBgBrush"],
            BorderBrush = (MediaBrush)Resources[isActive ? "PrimaryBorderBrush" : "ControlBorderBrush"]
        };

        StackPanel stack = new();
        Grid topRow = new();
        MediaBrush iconBrush = isActive ? System.Windows.Media.Brushes.White : (MediaBrush)Resources["TextPrimaryBrush"];
        FrameworkElement iconVisual = CreateVectorIcon(iconPath, iconBrush, 15);
        iconVisual.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        topRow.Children.Add(iconVisual);

        Border statusDot = new()
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(3.5),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Background = isActive
                ? new SolidColorBrush(MediaColor.FromArgb(235, 255, 255, 255))
                : (MediaBrush)Resources["SwitchTrackOffBrush"]
        };
        topRow.Children.Add(statusDot);

        stack.Children.Add(topRow);
        stack.Children.Add(new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 5, 0, 0),
            FontSize = 12,
            FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium,
            Foreground = isActive ? System.Windows.Media.Brushes.White : (MediaBrush)Resources["TextPrimaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        tile.Child = stack;

        tile.MouseEnter += (_, _) =>
        {
            HideSubmenuImmediate();
            if (!isActive)
            {
                tile.Background = (MediaBrush)Resources["PillHoverBrush"];
                tile.BorderBrush = (MediaBrush)Resources["ControlHoverBorderBrush"];
            }
            else
            {
                tile.Background = (MediaBrush)Resources["PrimaryHoverBrush"];
                tile.BorderBrush = (MediaBrush)Resources["ControlHoverBorderBrush"];
            }
        };
        tile.MouseLeave += (_, _) =>
        {
            tile.Opacity = 1.0;
            tile.Background = (MediaBrush)Resources[isActive ? "AccentGradientBrush" : "CardBgBrush"];
            tile.BorderBrush = (MediaBrush)Resources[isActive ? "PrimaryBorderBrush" : "ControlBorderBrush"];
        };
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };

        return tile;
    }

    private Border BuildSubmenuRow(
        int submenuIndex,
        string iconPath,
        string title,
        string badgeText,
        Action<StackPanel> populateSubmenu)
    {
        Border row = new()
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 1.5, 0, 1.5),
            Background = System.Windows.Media.Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand
        };

        Grid grid = new();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });

        FrameworkElement rowIcon = CreateVectorIcon(iconPath, (MediaBrush)Resources["TextSecondaryBrush"], 14);
        rowIcon.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        rowIcon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(rowIcon);

        TextBlock titleBlock = new()
        {
            Text = title,
            FontSize = 12.8,
            FontWeight = FontWeights.Medium,
            Foreground = (MediaBrush)Resources["TextPrimaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(titleBlock, 1);
        grid.Children.Add(titleBlock);

        if (!string.IsNullOrWhiteSpace(badgeText))
        {
            Border badge = new()
            {
                Background = (MediaBrush)Resources["AccentSoftBrush"],
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (MediaBrush)Resources["TextPrimaryBrush"],
                    MaxWidth = 92,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            Grid.SetColumn(badge, 2);
            grid.Children.Add(badge);
        }

        TextBlock chevron = new()
        {
            Text = "›",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = (MediaBrush)Resources["TextSecondaryBrush"],
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(chevron, 3);
        grid.Children.Add(chevron);

        row.Child = grid;

        void OpenThisSubmenu()
        {
            _activeSubmenuIndex = submenuIndex;
            ShowSubmenuNextToRow(row, populateSubmenu);
        }

        row.MouseEnter += (_, _) =>
        {
            row.Background = (MediaBrush)Resources["AccentSoftBrush"];
            OpenThisSubmenu();
        };
        row.MouseLeave += (_, _) =>
        {
            if (_activeSubmenuIndex != submenuIndex || !_submenu.IsVisible)
            {
                row.Background = System.Windows.Media.Brushes.Transparent;
            }
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenThisSubmenu();
        };

        return row;
    }

    private Border BuildToggleRow(
        string iconPath,
        string title,
        bool isActive,
        string? extraPillText,
        Action? onExtraPillClick,
        Action onRowClick)
    {
        Border row = new()
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 7.5, 10, 7.5),
            Margin = new Thickness(0, 1.5, 0, 1.5),
            Background = System.Windows.Media.Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand
        };

        Grid grid = new();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement rowIcon = CreateVectorIcon(iconPath, (MediaBrush)Resources["TextSecondaryBrush"], 14);
        rowIcon.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        rowIcon.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(rowIcon);

        TextBlock titleBlock = new()
        {
            Text = title,
            FontSize = 12.8,
            FontWeight = FontWeights.Medium,
            Foreground = (MediaBrush)Resources["TextPrimaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(titleBlock, 1);
        grid.Children.Add(titleBlock);

        if (!string.IsNullOrWhiteSpace(extraPillText) && onExtraPillClick is not null)
        {
            WpfButton testBtn = new()
            {
                Content = extraPillText,
                Style = (Style)Resources["SecondaryButtonStyle"],
                Padding = new Thickness(8, 2.5, 8, 2.5),
                FontSize = 11,
                Margin = new Thickness(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            testBtn.Click += (_, e) =>
            {
                e.Handled = true;
                onExtraPillClick();
            };
            Grid.SetColumn(testBtn, 2);
            grid.Children.Add(testBtn);
        }

        // Mini iOS Pill Switch Indicator
        Border miniTrack = new()
        {
            Width = 30,
            Height = 17,
            CornerRadius = new CornerRadius(8.5),
            VerticalAlignment = VerticalAlignment.Center,
            Background = (MediaBrush)Resources[isActive ? "AccentGradientBrush" : "SwitchTrackOffBrush"],
            Padding = new Thickness(2),
            Child = new Border
            {
                Width = 13,
                Height = 13,
                CornerRadius = new CornerRadius(6.5),
                Background = System.Windows.Media.Brushes.White,
                HorizontalAlignment = isActive ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left
            }
        };
        Grid.SetColumn(miniTrack, 3);
        grid.Children.Add(miniTrack);

        row.Child = grid;
        row.MouseEnter += (_, _) =>
        {
            HideSubmenuImmediate();
            row.Background = (MediaBrush)Resources["AccentSoftBrush"];
        };
        row.MouseLeave += (_, _) => row.Background = System.Windows.Media.Brushes.Transparent;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onRowClick();
        };

        return row;
    }

    private void PopulateCharacterSubmenu(StackPanel panel)
    {
        AppSettings settings = _host.Settings;
        foreach (CharacterPackDescriptor pack in _host.Characters)
        {
            bool isSelected = string.Equals(pack.Manifest.Id, settings.ActiveCharacterId, StringComparison.OrdinalIgnoreCase);
            string id = pack.Manifest.Id;
            panel.Children.Add(BuildSubmenuItem(
                avatar: GetOrLoadAvatar(pack),
                glyph: null,
                text: pack.Manifest.Name,
                checkedState: isSelected,
                enabled: true,
                onClick: () =>
                {
                    HideMenu();
                    _host.SelectCharacter(id);
                }));
        }
    }

    private void PopulateSquadSubmenu(StackPanel panel)
    {
        AppSettings settings = _host.Settings;
        AppLanguage lang = settings.Language;
        IReadOnlyList<SquadMemberSnapshot> squad = _host.GetSquadMembers();
        bool canAdd = squad.Count < AppSettings.MaxTotalPets;

        panel.Children.Add(BuildSubmenuSectionLabel(
            canAdd ? Localizer.Get(lang, "TraySquadAdd") : Localizer.Get(lang, "TraySquadMaxReached")));

        foreach (CharacterPackDescriptor pack in _host.Characters)
        {
            string spawnId = pack.Manifest.Id;
            panel.Children.Add(BuildSubmenuItem(
                avatar: GetOrLoadAvatar(pack),
                glyph: "+",
                text: pack.Manifest.Name,
                checkedState: false,
                enabled: canAdd,
                onClick: () =>
                {
                    HideMenu();
                    _host.AddSquadPet(spawnId);
                }));
        }

        if (squad.Count > 1)
        {
            panel.Children.Add(BuildDivider());
            foreach (SquadMemberSnapshot member in squad)
            {
                if (member.IsPrimary)
                {
                    continue;
                }

                string dismissLabel = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Localizer.Get(lang, "TraySquadRemoveItem"),
                    member.SlotIndex + 1,
                    member.CharacterName);
                int slot = member.SlotIndex;
                panel.Children.Add(BuildSubmenuItem(
                    avatar: null,
                    glyph: "−",
                    text: dismissLabel,
                    checkedState: false,
                    enabled: true,
                    onClick: () =>
                    {
                        HideMenu();
                        _host.RemoveSquadPet(slot);
                    }));
            }

            panel.Children.Add(BuildDivider());
            panel.Children.Add(BuildSubmenuItem(
                avatar: null,
                glyph: "✦",
                text: Localizer.Get(lang, "TraySquadClearExtras"),
                checkedState: false,
                enabled: true,
                onClick: () =>
                {
                    HideMenu();
                    _host.ClearExtraSquadPets();
                }));
        }
    }

    private void PopulateFocusSubmenu(StackPanel panel)
    {
        AppLanguage lang = _host.Settings.Language;
        FocusTimerSnapshot snap = _host.GetFocusSnapshot();

        if (snap.IsActive)
        {
            string pauseText = Localizer.Get(lang, snap.IsPaused ? "TrayFocusResume" : "TrayFocusPause");
            panel.Children.Add(BuildSubmenuItem(null, snap.IsPaused ? "▶" : "⏸", pauseText, false, true, () =>
            {
                HideMenu();
                _host.ToggleFocusTimerPause();
            }));

            if (snap.Mode == FocusTimerMode.PomodoroFocus)
            {
                panel.Children.Add(BuildSubmenuItem(null, IconCoffee, Localizer.Get(lang, "TrayFocusBreakNow"), false, true, () =>
                {
                    HideMenu();
                    _host.StartPomodoroBreak(5);
                }));
            }

            panel.Children.Add(BuildSubmenuItem(null, "M6,6 H18 V18 H6 Z", Localizer.Get(lang, "TrayFocusStop"), false, true, () =>
            {
                HideMenu();
                _host.StopFocusTimer();
            }));
            panel.Children.Add(BuildDivider());
        }

        panel.Children.Add(BuildSubmenuItem(null, IconClock, Localizer.Get(lang, "TrayPomodoroStart"), false, true, () =>
        {
            HideMenu();
            _host.StartPomodoro(25, 5);
        }));
        panel.Children.Add(BuildDivider());

        int[] presets = [5, 10, 15, 30];
        string[] keys = ["TrayQuick5m", "TrayQuick10m", "TrayQuick15m", "TrayQuick30m"];
        for (int i = 0; i < presets.Length; i++)
        {
            int mins = presets[i];
            panel.Children.Add(BuildSubmenuItem(null, IconClock, Localizer.Get(lang, keys[i]), false, true, () =>
            {
                HideMenu();
                _host.StartQuickReminder(mins);
            }));
        }

        panel.Children.Add(BuildSubmenuItem(null, "M3,17.25 V21 H6.75 L17.81,9.94 L14.06,6.19 L3,17.25 Z M20.71,7.04 C21.1,6.65 21.1,6.02 20.71,5.63 L18.37,3.29 C17.98,2.9 17.35,2.9 16.96,3.29 L15.13,5.12 L18.88,8.87 L20.71,7.04 Z", Localizer.Get(lang, "TrayQuickCustom"), false, true, () =>
        {
            HideMenu();
            _openQuickReminderAction();
        }));
    }

    private Border BuildSubmenuItem(
        BitmapImage? avatar,
        string? glyph,
        string text,
        bool checkedState,
        bool enabled,
        Action onClick)
    {
        Border item = new()
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 6.5, 9, 6.5),
            Margin = new Thickness(0, 1.5, 0, 1.5),
            Background = checkedState ? (MediaBrush)Resources["AccentSoftBrush"] : System.Windows.Media.Brushes.Transparent,
            Opacity = enabled ? 1.0 : 0.45,
            Cursor = enabled ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow
        };

        Grid grid = new();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (avatar is not null)
        {
            Border thumb = new()
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(7),
                Background = (MediaBrush)Resources["SubtleTileBgBrush"],
                Margin = new Thickness(0, 0, 8, 0),
                Child = new MediaImage { Source = avatar, Stretch = Stretch.Uniform, Margin = new Thickness(2) }
            };
            grid.Children.Add(thumb);
        }
        else if (!string.IsNullOrWhiteSpace(glyph))
        {
            if (glyph.StartsWith("M", StringComparison.Ordinal) && glyph.Contains(',', StringComparison.Ordinal))
            {
                FrameworkElement vec = CreateVectorIcon(glyph, (MediaBrush)Resources["TextSecondaryBrush"], 13);
                vec.Margin = new Thickness(2, 0, 7, 0);
                vec.VerticalAlignment = VerticalAlignment.Center;
                grid.Children.Add(vec);
            }
            else
            {
                TextBlock icon = new()
                {
                    Text = glyph,
                    FontSize = 12.5,
                    Width = 20,
                    Foreground = (MediaBrush)Resources["TextSecondaryBrush"],
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                grid.Children.Add(icon);
            }
        }

        TextBlock label = new()
        {
            Text = text,
            FontSize = 12.5,
            FontWeight = checkedState ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (MediaBrush)Resources["TextPrimaryBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        if (checkedState)
        {
            TextBlock check = new()
            {
                Text = "✓",
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                Foreground = (MediaBrush)Resources["AccentBrush"],
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(check, 2);
            grid.Children.Add(check);
        }

        item.Child = grid;
        if (enabled)
        {
            item.MouseEnter += (_, _) => item.Background = (MediaBrush)Resources["AccentSoftBrush"];
            item.MouseLeave += (_, _) => item.Background = checkedState
                ? (MediaBrush)Resources["AccentSoftBrush"]
                : System.Windows.Media.Brushes.Transparent;
            item.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                onClick();
            };
        }

        return item;
    }

    private TextBlock BuildSubmenuSectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = (MediaBrush)Resources["TextSecondaryBrush"],
        Margin = new Thickness(8, 2, 8, 4),
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private Border BuildDivider() => new()
    {
        Height = 1,
        Margin = new Thickness(4, 5, 4, 5),
        Background = (MediaBrush)Resources["DividerBrush"]
    };

    private void RebuildAndRelayoutInPlace()
    {
        double prevBottom = Top + ActualHeight;
        RebuildMainContent();
        UpdateLayout();

        // Keep bottom-anchored tray open aligned nicely if height changed slightly.
        if (Math.Abs(ActualHeight) > 10 && prevBottom > 0)
        {
            System.Windows.Point cursorPhys = PointToScreen(new System.Windows.Point(0, 0));
            MonitorDescriptor monitor = _host.GetMonitorAt((int)Math.Round(cursorPhys.X), (int)Math.Round(cursorPhys.Y));
            ClampCurrentPositionToMonitor(monitor);
        }
    }

    private void PlaceInsideMonitorWorkArea(int physicalX, int physicalY, MonitorDescriptor monitor)
    {
        Matrix fromDevice = GetFromDeviceMatrix(monitor.DpiScale);
        System.Windows.Point clickDip = fromDevice.Transform(new System.Windows.Point(physicalX, physicalY));
        System.Windows.Point workTopLeft = fromDevice.Transform(new System.Windows.Point(monitor.WorkArea.Left, monitor.WorkArea.Top));
        System.Windows.Point workBottomRight = fromDevice.Transform(new System.Windows.Point(monitor.WorkArea.Right, monitor.WorkArea.Bottom));

        double w = ActualWidth > 1 ? ActualWidth : MenuWidthDip;
        double h = ActualHeight > 1 ? ActualHeight : 380;

        double targetX = clickDip.X + 4;
        if (targetX + w > workBottomRight.X - 8)
        {
            targetX = clickDip.X - w - 4;
        }
        targetX = Math.Clamp(targetX, workTopLeft.X + 8, Math.Max(workTopLeft.X + 8, workBottomRight.X - w - 8));

        // Open upward if clicking near bottom (e.g. taskbar tray icon!).
        double targetY = clickDip.Y + h > workBottomRight.Y - 8
            ? clickDip.Y - h - 6
            : clickDip.Y + 4;
        targetY = Math.Clamp(targetY, workTopLeft.Y + 8, Math.Max(workTopLeft.Y + 8, workBottomRight.Y - h - 8));

        Left = targetX;
        Top = targetY;
    }

    private void ClampCurrentPositionToMonitor(MonitorDescriptor monitor)
    {
        Matrix fromDevice = GetFromDeviceMatrix(monitor.DpiScale);
        System.Windows.Point workTopLeft = fromDevice.Transform(new System.Windows.Point(monitor.WorkArea.Left, monitor.WorkArea.Top));
        System.Windows.Point workBottomRight = fromDevice.Transform(new System.Windows.Point(monitor.WorkArea.Right, monitor.WorkArea.Bottom));

        double maxRight = Math.Max(workTopLeft.X + 8, workBottomRight.X - ActualWidth - 8);
        double maxBottom = Math.Max(workTopLeft.Y + 8, workBottomRight.Y - ActualHeight - 8);
        Left = Math.Clamp(Left, workTopLeft.X + 8, maxRight);
        Top = Math.Clamp(Top, workTopLeft.Y + 8, maxBottom);
    }

    private void ShowSubmenuNextToRow(Border anchorRow, Action<StackPanel> populate)
    {
        _submenu.SyncTheme(_isDarkTheme);
        _submenu.Populate(populate, Resources);

        System.Windows.Point anchorScreenDip = anchorRow.IsLoaded
            ? anchorRow.PointToScreen(new System.Windows.Point(0, 0))
            : new System.Windows.Point(Left, Top);
        MonitorDescriptor monitor = _host.GetMonitorAt((int)Math.Round(anchorScreenDip.X), (int)Math.Round(anchorScreenDip.Y));
        Matrix fromDevice = GetFromDeviceMatrix(monitor.DpiScale);

        System.Windows.Point rowDip = anchorRow.IsLoaded
            ? fromDevice.Transform(anchorScreenDip)
            : new System.Windows.Point(Left, Top);
        System.Windows.Point workTopLeft = fromDevice.Transform(new System.Windows.Point(monitor.WorkArea.Left, monitor.WorkArea.Top));
        System.Windows.Point workBottomRight = fromDevice.Transform(new System.Windows.Point(monitor.WorkArea.Right, monitor.WorkArea.Bottom));

        if (!_submenu.IsVisible)
        {
            _submenu.Left = Left + Width + 6;
            _submenu.Top = rowDip.Y;
            _submenu.Show();
        }
        _submenu.UpdateLayout();

        double subW = _submenu.ActualWidth > 1 ? _submenu.ActualWidth : SubmenuWidthDip;
        double subH = _submenu.ActualHeight > 1 ? _submenu.ActualHeight : 180;

        double rightX = Left + ActualWidth + 6;
        double leftX = Left - subW - 6;
        double subX = rightX + subW <= workBottomRight.X - 8
            ? rightX
            : Math.Max(workTopLeft.X + 8, leftX);
        double subY = Math.Clamp(rowDip.Y - 6, workTopLeft.Y + 8, Math.Max(workTopLeft.Y + 8, workBottomRight.Y - subH - 8));

        _submenu.Left = subX;
        _submenu.Top = subY;
    }

    private void HideSubmenuImmediate()
    {
        _activeSubmenuIndex = -1;
        _submenu.HideSubmenu();
    }

    private Matrix GetFromDeviceMatrix(double fallbackDpiScale)
    {
        PresentationSource? src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget is not null)
        {
            return src.CompositionTarget.TransformFromDevice;
        }

        double inv = 1.0 / Math.Max(0.5, fallbackDpiScale);
        Matrix m = Matrix.Identity;
        m.Scale(inv, inv);
        return m;
    }

    private static FrameworkElement CreateVectorIcon(string pathData, MediaBrush fill, double size)
    {
        System.Windows.Shapes.Path vector = new()
        {
            Data = Geometry.Parse(pathData),
            Fill = fill,
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
            SnapsToDevicePixels = true
        };
        return vector;
    }

    private void PlayRevealAnimation()
    {
        // Animate inner content rather than Window.Opacity so Win11 DWM Acrylic backdrop stays active.
        DoubleAnimation contentFade = new(0.25, 1.0, TimeSpan.FromMilliseconds(115))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        _rootStack.BeginAnimation(OpacityProperty, contentFade);

        if (_rootStack.RenderTransform is TranslateTransform shift)
        {
            DoubleAnimation slideUp = new(6.0, 0.0, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            shift.BeginAnimation(TranslateTransform.YProperty, slideUp);
        }
    }

    private void OnDeactivateCheckRequested()
    {
        if (_disposed)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_disposed && !IsActive && !_submenu.IsActive)
            {
                HideMenu();
            }
        });
    }

    private void OnMenuKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_submenu.IsVisible)
            {
                HideSubmenuImmediate();
            }
            else
            {
                HideMenu();
            }
        }
    }

    private void OnMenuClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_disposed)
        {
            e.Cancel = true;
            HideMenu();
        }
    }

    private BitmapImage? GetOrLoadAvatar(CharacterPackDescriptor pack)
    {
        if (_avatarCache.TryGetValue(pack.Manifest.Id, out BitmapImage? cached))
        {
            return cached;
        }

        byte[]? bytes = SpriteFrameCache.TryExtractPreviewPng(pack);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        using MemoryStream ms = new(bytes);
        BitmapImage bmp = new();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();

        _avatarCache[pack.Manifest.Id] = bmp;
        return bmp;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _submenu.Dispose();
        _avatarCache.Clear();
        Close();
    }

    private sealed class GlassSubmenuWindow : Window, IDisposable
    {
        private readonly Border _shell;
        private readonly StackPanel _stack;
        private readonly Action _onDeactivateCheck;
        private bool _disposed;

        public GlassSubmenuWindow(Action onDeactivateCheck)
        {
            _onDeactivateCheck = onDeactivateCheck;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = false;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Width = SubmenuWidthDip;
            Background = new SolidColorBrush(MediaColor.FromArgb(1, 0, 0, 0));

            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                GlassFrameThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            });

            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/DeskMate.App;component/UI/LiquidGlassResources.xaml", UriKind.RelativeOrAbsolute)
            });

            _stack = new StackPanel();
            _shell = new Border
            {
                Width = SubmenuWidthDip,
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(8),
                Child = _stack
            };
            Content = _shell;

            SourceInitialized += (_, _) =>
            {
                bool dark = DwmThemeHelper.IsWindowsDarkMode();
                bool liveBlur = LiquidGlassTheme.EnableWindowAcrylicComposition(this, dark);
                ApplyTheme(dark, liveBlur);
            };

            Deactivated += (_, _) => _onDeactivateCheck();
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    HideSubmenu();
                }
            };
            Closing += (_, e) =>
            {
                if (!_disposed)
                {
                    e.Cancel = true;
                    HideSubmenu();
                }
            };
        }

        public void SyncTheme(bool dark)
        {
            bool liveBlur = LiquidGlassTheme.EnableWindowAcrylicComposition(this, dark);
            ApplyTheme(dark, liveBlur);
        }

        public void Populate(Action<StackPanel> populator, ResourceDictionary parentResources)
        {
            _stack.Children.Clear();
            _shell.Background = (MediaBrush)Resources["AppBgBrush"];
            _shell.BorderBrush = (MediaBrush)Resources["CardSpecularBrush"];
            _shell.BorderThickness = new Thickness(1);
            populator(_stack);
            _ = parentResources;
        }

        public void HideSubmenu()
        {
            if (IsVisible)
            {
                Hide();
            }
        }

        private void ApplyTheme(bool dark, bool liveBlur)
        {
            LiquidGlassTheme.ApplyPalette(Resources, dark, liveBlur);
            _shell.Background = (MediaBrush)Resources["AppBgBrush"];
            _shell.BorderBrush = (MediaBrush)Resources["CardSpecularBrush"];
            _shell.BorderThickness = new Thickness(1);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Close();
        }
    }
}
