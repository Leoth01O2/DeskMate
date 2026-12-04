using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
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
    private const double MenuWidthDip = 304.0;
    private const double SubmenuWidthDip = 252.0;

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

        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/DeskMate.App;component/UI/LiquidGlassResources.xaml", UriKind.RelativeOrAbsolute)
        });

        _rootStack = new StackPanel();
        _shellBorder = new Border
        {
            Width = MenuWidthDip,
            Padding = new Thickness(11),
            Child = _rootStack
        };
        Content = _shellBorder;

        _submenu = new GlassSubmenuWindow(OnDeactivateCheckRequested);

        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            _isDarkTheme = DwmThemeHelper.IsWindowsDarkMode();
            bool liveBlur = DwmThemeHelper.TryEnableLiquidGlassBackdrop(hwnd, _isDarkTheme, useAcrylic: true, suppressSystemBorder: true);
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
        nint hwnd = new WindowInteropHelper(this).Handle;
        bool liveBlur = hwnd != nint.Zero &&
                        DwmThemeHelper.TryEnableLiquidGlassBackdrop(hwnd, _isDarkTheme, useAcrylic: true, suppressSystemBorder: true);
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
            // Show briefly with pre-estimated coordinates so PresentationSource exists for exact per-monitor placement.
            Left = physicalX / estDpi;
            Top = physicalY / estDpi;
            Opacity = 0;
            Show();
            _hasShownOnce = true;
        }
        else
        {
            Left = physicalX / estDpi;
            Top = physicalY / estDpi;
            if (!IsVisible)
            {
                Opacity = 0;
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
            glyph: isFree ? "🐾" : "📌",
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
            glyph: "👁",
            label: Localizer.Get(lang, "TileClickThrough"),
            isActive: settings.ClickThrough,
            margin: new Thickness(4, 0, 0, 4),
            onClick: () =>
            {
                _host.SetClickThrough(!_host.Settings.ClickThrough);
                RebuildAndRelayoutInPlace();
            }));

        toggleGrid.Children.Add(BuildQuickTile(
            glyph: "🖱",
            label: Localizer.Get(lang, "TileCursorControl"),
            isActive: settings.EnableCursorControl,
            margin: new Thickness(0, 4, 4, 0),
            onClick: () =>
            {
                _host.SetCursorControlEnabled(!_host.Settings.EnableCursorControl);
                RebuildAndRelayoutInPlace();
            }));

        toggleGrid.Children.Add(BuildQuickTile(
            glyph: "🎵",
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
            glyph: "🎭",
            title: Localizer.Get(lang, "TrayCharacter"),
            badgeText: active.Manifest.Name,
            populateSubmenu: PopulateCharacterSubmenu));

        string squadBadge = squad.Count > 1 ? $"{squad.Count}/{AppSettings.MaxTotalPets}" : string.Empty;
        _rootStack.Children.Add(BuildSubmenuRow(
            submenuIndex: 1,
            glyph: "🫂",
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
            glyph: "⏱",
            title: Localizer.Get(lang, "TrayFocusMenu"),
            badgeText: focusBadge,
            populateSubmenu: PopulateFocusSubmenu));

        _rootStack.Children.Add(BuildToggleRow(
            glyph: "⚡",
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
            glyph: "☕",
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

        WpfButton settingsBtn = new()
        {
            Content = $"⚙  {Localizer.Get(lang, "MenuBtnSettings")}",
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
            BorderBrush = (MediaBrush)Resources["CardSpecularBrush"],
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
            statusLine += $" • ⏱ {rem:mm\\:ss}";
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

        WpfButton summonBtn = new()
        {
            Content = $"⌖ {Localizer.Get(lang, "TileSummonShort")}",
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

    private Border BuildQuickTile(string glyph, string label, bool isActive, Thickness margin, Action onClick)
    {
        Border tile = new()
        {
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = margin,
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = (MediaBrush)Resources[isActive ? "AccentGradientBrush" : "CardBgBrush"],
            BorderBrush = isActive
                ? new SolidColorBrush(MediaColor.FromArgb(140, 255, 255, 255))
                : (MediaBrush)Resources["CardSpecularBrush"]
        };

        StackPanel stack = new();
        Grid topRow = new();
        topRow.Children.Add(new TextBlock
        {
            Text = glyph,
            FontSize = 14,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        });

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
            }
            else
            {
                tile.Opacity = 0.92;
            }
        };
        tile.MouseLeave += (_, _) =>
        {
            tile.Opacity = 1.0;
            tile.Background = (MediaBrush)Resources[isActive ? "AccentGradientBrush" : "CardBgBrush"];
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
        string glyph,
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
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });

        grid.Children.Add(new TextBlock
        {
            Text = glyph,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });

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
        string glyph,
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
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new TextBlock
        {
            Text = glyph,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });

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
                panel.Children.Add(BuildSubmenuItem(null, "☕", Localizer.Get(lang, "TrayFocusBreakNow"), false, true, () =>
                {
                    HideMenu();
                    _host.StartPomodoroBreak(5);
                }));
            }

            panel.Children.Add(BuildSubmenuItem(null, "⏹", Localizer.Get(lang, "TrayFocusStop"), false, true, () =>
            {
                HideMenu();
                _host.StopFocusTimer();
            }));
            panel.Children.Add(BuildDivider());
        }

        panel.Children.Add(BuildSubmenuItem(null, "🍅", Localizer.Get(lang, "TrayPomodoroStart"), false, true, () =>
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
            panel.Children.Add(BuildSubmenuItem(null, "⏲", Localizer.Get(lang, keys[i]), false, true, () =>
            {
                HideMenu();
                _host.StartQuickReminder(mins);
            }));
        }

        panel.Children.Add(BuildSubmenuItem(null, "✎", Localizer.Get(lang, "TrayQuickCustom"), false, true, () =>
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

    private void PlayRevealAnimation()
    {
        DoubleAnimation fade = new(0.0, 1.0, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, fade);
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

            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/DeskMate.App;component/UI/LiquidGlassResources.xaml", UriKind.RelativeOrAbsolute)
            });

            _stack = new StackPanel();
            _shell = new Border
            {
                Width = SubmenuWidthDip,
                Padding = new Thickness(8),
                Child = _stack
            };
            Content = _shell;

            SourceInitialized += (_, _) =>
            {
                nint hwnd = new WindowInteropHelper(this).Handle;
                bool dark = DwmThemeHelper.IsWindowsDarkMode();
                bool liveBlur = DwmThemeHelper.TryEnableLiquidGlassBackdrop(hwnd, dark, useAcrylic: true, suppressSystemBorder: true);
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
            nint hwnd = new WindowInteropHelper(this).Handle;
            bool liveBlur = hwnd != nint.Zero &&
                            DwmThemeHelper.TryEnableLiquidGlassBackdrop(hwnd, dark, useAcrylic: true, suppressSystemBorder: true);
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
