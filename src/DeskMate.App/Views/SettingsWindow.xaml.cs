using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskMate.App.Host;
using DeskMate.App.Localization;
using DeskMate.Core.Engine;
using DeskMate.Core.Models;
using DeskMate.Platform.Windows.Lifecycle;
using DeskMate.Platform.Windows.Rendering;

namespace DeskMate.App.Views;

/// <summary>
/// Lazy-loaded control center synchronized with Windows 11 Light/Dark mode without white startup flash.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly PetRuntimeHost _host;
    private readonly DispatcherTimer _diagTimer;
    private readonly Dictionary<string, BitmapImage> _previewCache = new(StringComparer.OrdinalIgnoreCase);
    private int _activeTab;
    private bool _suppressUiEvents;

    public SettingsWindow(PetRuntimeHost host)
    {
        _host = host;
        bool isDark = DwmThemeHelper.IsWindowsDarkMode();

        InitializeComponent();

        // Apply matching OS Dark/Light resources after BAML dictionary keys load, before Show(), to prevent white flash.
        ApplyThemeResources(isDark);

        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            DwmThemeHelper.ApplyTitleBarTheme(hwnd, DwmThemeHelper.IsWindowsDarkMode());
        };

        _host.StateOrSettingsChanged += OnHostChanged;

        _diagTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _diagTimer.Tick += (_, _) => RefreshDiagnostics();
        _diagTimer.Start();

        Closed += OnWindowClosed;

        SyncControlsFromSettings();
        ApplyLocalization();
        _previewCache.Clear();
        RebuildSquadBar();
        RebuildCharacterCards();
        RefreshDiagnostics();
        SelectTab(0);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _diagTimer.Stop();
        _host.StateOrSettingsChanged -= OnHostChanged;
        _previewCache.Clear();
    }

    private void OnHostChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnHostChanged);
            return;
        }

        SyncControlsFromSettings();
        ApplyLocalization();
        _previewCache.Clear();
        RebuildSquadBar();
        RebuildCharacterCards();
        RefreshDiagnostics();
    }

    private void ApplyThemeResources(bool dark)
    {
        if (dark)
        {
            Resources["AppBgBrush"] = CreateBrush(24, 26, 32);
            Resources["SidebarBgBrush"] = CreateBrush(31, 34, 42);
            Resources["CardBgBrush"] = CreateBrush(38, 41, 51);
            Resources["CardBorderBrush"] = CreateBrush(58, 63, 78);
            Resources["TextPrimaryBrush"] = CreateBrush(242, 244, 248);
            Resources["TextSecondaryBrush"] = CreateBrush(164, 173, 190);
            Resources["AccentBrush"] = CreateBrush(59, 130, 246);
            Resources["AccentSoftBrush"] = CreateBrush(49, 64, 96);
        }
        else
        {
            Resources["AppBgBrush"] = CreateBrush(243, 245, 249);
            Resources["SidebarBgBrush"] = CreateBrush(234, 239, 246);
            Resources["CardBgBrush"] = CreateBrush(255, 255, 255);
            Resources["CardBorderBrush"] = CreateBrush(221, 227, 236);
            Resources["TextPrimaryBrush"] = CreateBrush(24, 28, 36);
            Resources["TextSecondaryBrush"] = CreateBrush(91, 100, 116);
            Resources["AccentBrush"] = CreateBrush(37, 99, 235);
            Resources["AccentSoftBrush"] = CreateBrush(220, 231, 254);
        }
    }

    private static SolidColorBrush CreateBrush(byte r, byte g, byte b)
    {
        SolidColorBrush brush = new(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private void SyncControlsFromSettings()
    {
        _suppressUiEvents = true;
        try
        {
            AppSettings s = _host.Settings;
            ModeFreeRadio.IsChecked = s.MovementMode == MovementMode.FreeRoam;
            ModePinnedRadio.IsChecked = s.MovementMode == MovementMode.Pinned;
            WalkSpeedSlider.Value = s.WalkSpeedDipPerSec;
            ActivityFreqCombo.SelectedIndex = s.ActivityFrequency switch
            {
                ActivityFrequency.Relaxed => 0,
                ActivityFrequency.Lively => 2,
                _ => 1
            };
            GravityCheck.IsChecked = s.EnableGravity;
            DialoguesCheck.IsChecked = s.EnableDialogues;
            IdleActionsCheck.IsChecked = s.AllowIdleActions;
            WallClimbCheck.IsChecked = s.AllowWallClimb;
            WindowPerchCheck.IsChecked = s.PerchOnWindows;
            ThrowBounceCheck.IsChecked = s.EnableThrowBounce;
            CursorPlayCheck.IsChecked = s.EnableCursorPlay;
            CursorControlCheck.IsChecked = s.EnableCursorControl;
            AudioVibeCheck.IsChecked = s.EnableAudioVibe;

            BreakEnableCheck.IsChecked = s.BreakReminderEnabled;
            BreakIntervalSlider.Value = s.BreakIntervalMinutes;
            BreakIntervalSlider.IsEnabled = s.BreakReminderEnabled;
            BreakResetSleepCheck.IsChecked = s.ResetBreakOnSleep;

            ScaleSlider.Value = s.Scale;
            OpacitySlider.Value = s.Opacity;
            MaxFpsSlider.Value = s.MaxFps;
            ClickThroughCheck.IsChecked = s.ClickThrough;
            HideFullscreenCheck.IsChecked = s.HideOnFullscreen;
            StartupCheck.IsChecked = s.StartWithWindows;

            LanguageCombo.SelectedIndex = s.Language == AppLanguage.En ? 1 : 0;
            UpdateSliderLabels();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void UpdateSliderLabels()
    {
        WalkSpeedValueText.Text = $"{(int)Math.Round(WalkSpeedSlider.Value)} px/s";
        BreakIntervalValueText.Text = $"{(int)Math.Round(BreakIntervalSlider.Value)} min";
        ScaleValueText.Text = $"{(int)Math.Round(ScaleSlider.Value * 100)}%";
        OpacityValueText.Text = $"{(int)Math.Round(OpacitySlider.Value * 100)}%";
        MaxFpsValueText.Text = $"{(int)Math.Round(MaxFpsSlider.Value)} FPS";
    }

    private void ApplyLocalization()
    {
        AppLanguage lang = _host.Settings.Language;

        Title = Localizer.Get(lang, "AppTitle");
        SubtitleText.Text = Localizer.Get(lang, "AppSubtitle");
        NavCharactersBtn.Content = Localizer.Get(lang, "NavCharacters");
        NavBehaviorBtn.Content = Localizer.Get(lang, "NavBehavior");
        NavDisplayBtn.Content = Localizer.Get(lang, "NavDisplay");
        NavDiagnosticsBtn.Content = Localizer.Get(lang, "NavDiagnostics");
        SummonSidebarBtn.Content = Localizer.Get(lang, "BtnSummonNow");
        FooterNoteText.Text = Localizer.Get(lang, "FooterNote");

        CharsHeaderText.Text = Localizer.Get(lang, "CharsHeader");
        CharsDescText.Text = Localizer.Get(lang, "CharsDesc");
        CreateCharacterBtn.Content = Localizer.Get(lang, "BtnCreateCharacter");
        ImportZipBtn.Content = Localizer.Get(lang, "BtnImportZip");
        OpenCharsFolderBtn.Content = Localizer.Get(lang, "BtnOpenCharsFolder");
        ReloadPacksBtn.Content = Localizer.Get(lang, "BtnReloadPacks");

        BehaviorHeaderText.Text = Localizer.Get(lang, "BehaviorHeader");
        BehaviorDescText.Text = Localizer.Get(lang, "BehaviorDesc");
        ModeTitleText.Text = Localizer.Get(lang, "ModeLabel");
        ModeFreeRadio.Content = Localizer.Get(lang, "ModeFreeDesc");
        ModePinnedRadio.Content = Localizer.Get(lang, "ModePinnedDesc");
        WalkSpeedLabelText.Text = Localizer.Get(lang, "WalkSpeedLabel");
        ActivityFreqLabelText.Text = Localizer.Get(lang, "ActivityFreqLabel");
        FreqRelaxedItem.Content = Localizer.Get(lang, "ActivityFreqRelaxed");
        FreqBalancedItem.Content = Localizer.Get(lang, "ActivityFreqBalanced");
        FreqLivelyItem.Content = Localizer.Get(lang, "ActivityFreqLively");
        GravityCheck.Content = Localizer.Get(lang, "GravityLabel");
        DialoguesCheck.Content = Localizer.Get(lang, "DialoguesLabel");
        IdleActionsCheck.Content = Localizer.Get(lang, "IdleActionsLabel");
        WallClimbCheck.Content = Localizer.Get(lang, "WallClimbLabel");
        WindowPerchCheck.Content = Localizer.Get(lang, "WindowPerchLabel");
        ThrowBounceCheck.Content = Localizer.Get(lang, "ThrowBounceLabel");
        CursorPlayCheck.Content = Localizer.Get(lang, "CursorPlayLabel");
        CursorControlCheck.Content = Localizer.Get(lang, "CursorControlLabel");
        AudioVibeCheck.Content = Localizer.Get(lang, "AudioVibeLabel");

        BreakTitleText.Text = Localizer.Get(lang, "BreakSectionTitle");
        BreakEnableCheck.Content = Localizer.Get(lang, "BreakEnableLabel");
        BreakIntervalLabelText.Text = Localizer.Get(lang, "BreakIntervalLabel");
        BreakResetSleepCheck.Content = Localizer.Get(lang, "BreakResetSleepLabel");
        TestBreakBtn.Content = Localizer.Get(lang, "BtnTestBreak");
        ResetBreakBtn.Content = Localizer.Get(lang, "BtnResetBreak");

        FocusTitleText.Text = Localizer.Get(lang, "FocusSectionTitle");
        StartPomodoroBtn.Content = Localizer.Get(lang, "BtnStartPomodoro");
        Quick5Btn.Content = Localizer.Get(lang, "BtnStartQuick5");
        Quick10Btn.Content = Localizer.Get(lang, "BtnStartQuick10");
        Quick15Btn.Content = Localizer.Get(lang, "BtnStartQuick15");
        Quick30Btn.Content = Localizer.Get(lang, "BtnStartQuick30");
        QuickCustomBtn.Content = Localizer.Get(lang, "BtnCustomReminder");
        StopFocusBtn.Content = Localizer.Get(lang, "BtnStopTimer");
        UpdateFocusUi(lang);

        DisplayHeaderText.Text = Localizer.Get(lang, "DisplayHeader");
        DisplayDescText.Text = Localizer.Get(lang, "DisplayDesc");
        ScaleLabelText.Text = Localizer.Get(lang, "ScaleLabel");
        OpacityLabelText.Text = Localizer.Get(lang, "OpacityLabel");
        MaxFpsLabelText.Text = Localizer.Get(lang, "MaxFpsLabel");
        ClickThroughCheck.Content = Localizer.Get(lang, "ClickThroughLabel");
        HideFullscreenCheck.Content = Localizer.Get(lang, "FullscreenLabel");
        StartupCheck.Content = Localizer.Get(lang, "StartupLabel");
        LanguageLabelText.Text = Localizer.Get(lang, "LanguageLabel");

        DiagHeaderText.Text = Localizer.Get(lang, "DiagHeader");
        DiagDescText.Text = Localizer.Get(lang, "DiagDesc");
        DiagRamLabel.Text = Localizer.Get(lang, "DiagRam");
        DiagCpuLabel.Text = Localizer.Get(lang, "DiagCpu");
        DiagGdiLabel.Text = Localizer.Get(lang, "DiagGdi");
        DiagStateLabel.Text = Localizer.Get(lang, "DiagState");
        DiagDpiLabel.Text = Localizer.Get(lang, "DiagDpi");
        DiagWarningsTitle.Text = Localizer.Get(lang, "DiagWarnings");
        OpenLogsBtn.Content = Localizer.Get(lang, "BtnOpenLogs");
        DiagSummonBtn.Content = Localizer.Get(lang, "BtnSummonNow");
        SquadClearBtn.Content = Localizer.Get(lang, "BtnSquadClear");
    }

    private void RebuildSquadBar()
    {
        AppLanguage lang = _host.Settings.Language;
        IReadOnlyList<SquadMemberSnapshot> squad = _host.GetSquadMembers();

        SquadBarTitleText.Text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Localizer.Get(lang, "SquadBarTitle"),
            squad.Count,
            AppSettings.MaxTotalPets);
        SquadClearBtn.IsEnabled = squad.Count > 1;
        SquadClearBtn.Visibility = squad.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        SquadChipsPanel.Children.Clear();
        foreach (SquadMemberSnapshot member in squad)
        {
            if (member.IsPrimary)
            {
                Border primaryBadge = new()
                {
                    Background = (System.Windows.Media.Brush)FindResource("AccentSoftBrush"),
                    BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 6, 4),
                    Child = new TextBlock
                    {
                        Text = $"★ #1 {member.CharacterName} ({Localizer.Get(lang, "SquadPrimaryTag")})",
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
                    }
                };
                SquadChipsPanel.Children.Add(primaryBadge);
            }
            else
            {
                int slot = member.SlotIndex;
                System.Windows.Controls.Button removeChip = new()
                {
                    Content = $"#{slot + 1} {member.CharacterName}  ×",
                    Style = (Style)FindResource("SecondaryButtonStyle"),
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 6, 4),
                    FontSize = 12
                };
                removeChip.Click += (_, _) => _host.RemoveSquadPet(slot);
                SquadChipsPanel.Children.Add(removeChip);
            }
        }
    }

    private void OnSquadClearClicked(object sender, RoutedEventArgs e) => _host.ClearExtraSquadPets();

    private void RebuildCharacterCards()
    {
        CharactersListPanel.Children.Clear();
        AppLanguage lang = _host.Settings.Language;
        string activeId = _host.ActiveCharacter.Manifest.Id;
        bool canSpawnExtra = _host.GetSquadMembers().Count < AppSettings.MaxTotalPets;

        foreach (CharacterPackDescriptor pack in _host.Characters)
        {
            bool isActive = string.Equals(pack.Manifest.Id, activeId, StringComparison.OrdinalIgnoreCase);

            Border card = new()
            {
                Style = (Style)FindResource("CardStyle"),
                BorderBrush = isActive ? (System.Windows.Media.Brush)FindResource("AccentBrush") : (System.Windows.Media.Brush)FindResource("CardBorderBrush"),
                BorderThickness = isActive ? new Thickness(2) : new Thickness(1)
            };

            Grid grid = new();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border avatarFrame = new()
            {
                Width = 68,
                Height = 68,
                CornerRadius = new CornerRadius(10),
                Background = (System.Windows.Media.Brush)FindResource("SidebarBgBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };

            BitmapImage? previewImg = GetOrLoadPreview(pack);
            if (previewImg is not null)
            {
                avatarFrame.Child = new System.Windows.Controls.Image
                {
                    Source = previewImg,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(4)
                };
            }
            Grid.SetColumn(avatarFrame, 0);
            grid.Children.Add(avatarFrame);

            StackPanel info = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) };
            StackPanel titleRow = new() { Orientation = System.Windows.Controls.Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = pack.Manifest.Name,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = $"  •  {pack.Manifest.Animations.Count} {Localizer.Get(lang, "StatesLabel")}  •  {pack.Manifest.RenderHint}",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
            });

            string desc = lang == AppLanguage.En
                ? (string.IsNullOrWhiteSpace(pack.Manifest.DescriptionEn) ? pack.Manifest.DescriptionVi : pack.Manifest.DescriptionEn)
                : (string.IsNullOrWhiteSpace(pack.Manifest.DescriptionVi) ? pack.Manifest.DescriptionEn : pack.Manifest.DescriptionVi);

            string badge = _host.IsUserCharacterPack(pack)
                ? Localizer.Get(lang, "BadgeCustom")
                : Localizer.Get(lang, "BadgeBuiltIn");

            info.Children.Add(titleRow);
            info.Children.Add(new TextBlock
            {
                Text = desc,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 2),
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
            });
            info.Children.Add(new TextBlock
            {
                Text = $"[{badge}] • v{pack.Manifest.Version} • {pack.Manifest.Author}",
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
            });

            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            StackPanel btnCol = new()
            {
                Orientation = System.Windows.Controls.Orientation.Vertical,
                VerticalAlignment = VerticalAlignment.Center
            };

            System.Windows.Controls.Button actionBtn = new()
            {
                Content = isActive ? Localizer.Get(lang, "BtnApply") : Localizer.Get(lang, "BtnSelect"),
                Style = (Style)FindResource(isActive ? "SecondaryButtonStyle" : "PrimaryButtonStyle"),
                IsEnabled = !isActive,
                MinWidth = 116
            };
            string id = pack.Manifest.Id;
            actionBtn.Click += (_, _) => _host.SelectCharacter(id);
            btnCol.Children.Add(actionBtn);

            System.Windows.Controls.Button spawnBtn = new()
            {
                Content = Localizer.Get(lang, "BtnSpawnExtra"),
                Style = (Style)FindResource("SecondaryButtonStyle"),
                IsEnabled = canSpawnExtra,
                Margin = new Thickness(0, 5, 0, 0),
                MinWidth = 116
            };
            spawnBtn.Click += (_, _) => _host.AddSquadPet(id);
            btnCol.Children.Add(spawnBtn);

            StackPanel subActions = new()
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 0)
            };

            System.Windows.Controls.Button exportBtn = new()
            {
                Content = Localizer.Get(lang, "BtnExportZip"),
                Style = (Style)FindResource("SecondaryButtonStyle"),
                Margin = new Thickness(0, 0, 4, 0),
                MinWidth = 62
            };
            exportBtn.Click += (_, _) => ExportCharacterZip(pack);
            subActions.Children.Add(exportBtn);

            System.Windows.Controls.Button editBtn = new()
            {
                Content = Localizer.Get(lang, "BtnEditCharacter"),
                Style = (Style)FindResource("SecondaryButtonStyle"),
                MinWidth = 48
            };
            editBtn.Click += (_, _) => OpenCharacterEditor(pack);
            subActions.Children.Add(editBtn);

            if (_host.IsUserCharacterPack(pack))
            {
                System.Windows.Controls.Button deleteBtn = new()
                {
                    Content = Localizer.Get(lang, "BtnDeleteCharacter"),
                    Style = (Style)FindResource("SecondaryButtonStyle"),
                    Margin = new Thickness(4, 0, 0, 0),
                    MinWidth = 48
                };
                deleteBtn.Click += (_, _) => ConfirmDeleteCustomCharacter(pack);
                subActions.Children.Add(deleteBtn);
            }

            btnCol.Children.Add(subActions);
            Grid.SetColumn(btnCol, 2);
            grid.Children.Add(btnCol);

            card.Child = grid;
            CharactersListPanel.Children.Add(card);
        }
    }

    private BitmapImage? GetOrLoadPreview(CharacterPackDescriptor pack)
    {
        if (_previewCache.TryGetValue(pack.Manifest.Id, out BitmapImage? cached))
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

        _previewCache[pack.Manifest.Id] = bmp;
        return bmp;
    }

    private void RefreshDiagnostics()
    {
        DiagnosticsSnapshot snap = _host.GetDiagnosticsSnapshot();
        AppLanguage lang = _host.Settings.Language;

        DiagRamValue.Text = $"{snap.WorkingSetMb:F1} MB";
        DiagCpuValue.Text = $"{snap.CpuPercent:F2}% ({_host.MeasuredPresentFps} present FPS)";
        DiagGdiValue.Text = snap.GdiHandles.ToString(System.Globalization.CultureInfo.InvariantCulture);
        DiagStateValue.Text = snap.ActivePetCount > 1
            ? $"{snap.ActiveState} ({snap.ActiveClipKey}) @ ({snap.PositionX:F0}, {snap.PositionY:F0}) • {snap.ActivePetCount} pets"
            : $"{snap.ActiveState} ({snap.ActiveClipKey}) @ ({snap.PositionX:F0}, {snap.PositionY:F0})";
        DiagDpiValue.Text = $"{snap.MonitorName} • {(int)Math.Round(snap.DpiScale * 100)}% DPI" + (snap.IsHiddenByFullscreen ? " [Fullscreen Hidden]" : string.Empty);

        TimeSpan remaining = TimeSpan.FromSeconds(snap.SecondsUntilBreak);
        BreakCountdownText.Text = _host.Settings.BreakReminderEnabled
            ? $"{Localizer.Get(lang, "BreakNextIn")} {remaining:mm\\:ss}"
            : $"{Localizer.Get(lang, "BreakNextIn")} --:--";

        UpdateFocusUi(lang);

        DiagWarningsBody.Text = snap.PackWarnings.Count == 0
            ? Localizer.Get(lang, "NoWarnings")
            : string.Join(Environment.NewLine, snap.PackWarnings);
    }

    private void SelectTab(int index)
    {
        _activeTab = index;
        CharactersPage.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        BehaviorPage.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        DisplayPage.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsPage.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        System.Windows.Media.Brush activeBg = (System.Windows.Media.Brush)FindResource("AccentSoftBrush");
        System.Windows.Media.Brush transparent = System.Windows.Media.Brushes.Transparent;
        NavCharactersBtn.Background = index == 0 ? activeBg : transparent;
        NavBehaviorBtn.Background = index == 1 ? activeBg : transparent;
        NavDisplayBtn.Background = index == 2 ? activeBg : transparent;
        NavDiagnosticsBtn.Background = index == 3 ? activeBg : transparent;

        if (_activeTab == 3)
        {
            RefreshDiagnostics();
        }
    }

    private void OnNavClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int idx))
        {
            SelectTab(idx);
        }
    }

    private void OnCreateCharacterClicked(object sender, RoutedEventArgs e) => OpenCharacterEditor(null);

    private void OnImportZipClicked(object sender, RoutedEventArgs e)
    {
        AppLanguage lang = _host.Settings.Language;
        Microsoft.Win32.OpenFileDialog dlg = new()
        {
            Title = Localizer.Get(lang, "BtnImportZip"),
            Filter = "DeskMate Character Pack (*.zip)|*.zip"
        };

        if (dlg.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            DeskMate.Core.Validation.ValidationResult result = _host.ImportCharacterPackZip(dlg.FileName, selectAfterImport: true);
            if (!result.IsValid || result.Descriptor is null)
            {
                string msg = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Localizer.Get(lang, "ImportZipFailed"),
                    string.Join(Environment.NewLine, result.Errors));
                System.Windows.MessageBox.Show(this, msg, "DeskMate", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _previewCache.Clear();
            RebuildCharacterCards();
            RefreshDiagnostics();
            string okMsg = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Localizer.Get(lang, "ImportZipSuccess"),
                result.Descriptor.Manifest.Name);
            System.Windows.MessageBox.Show(this, okMsg, "DeskMate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "DeskMate", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportCharacterZip(CharacterPackDescriptor pack)
    {
        AppLanguage lang = _host.Settings.Language;
        Microsoft.Win32.SaveFileDialog dlg = new()
        {
            Title = Localizer.Get(lang, "BtnExportZip"),
            FileName = $"{pack.Manifest.Id}.deskmate.zip",
            DefaultExt = ".zip",
            Filter = "DeskMate Character Pack (*.zip)|*.zip"
        };

        if (dlg.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _host.ExportCharacterPackZip(pack, dlg.FileName);
            string okMsg = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Localizer.Get(lang, "ExportZipSuccess"),
                dlg.FileName);
            System.Windows.MessageBox.Show(this, okMsg, "DeskMate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, "DeskMate", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenCharacterEditor(CharacterPackDescriptor? pack)
    {
        try
        {
            CharacterEditorWindow editor = new(_host, pack) { Owner = this };
            if (editor.ShowDialog() == true)
            {
                _previewCache.Clear();
                RebuildCharacterCards();
                RefreshDiagnostics();
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                this,
                ex.Message,
                "DeskMate",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void ConfirmDeleteCustomCharacter(CharacterPackDescriptor pack)
    {
        AppLanguage lang = _host.Settings.Language;
        string msg = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Localizer.Get(lang, "ConfirmDeleteCharBody"),
            pack.Manifest.Name);
        if (System.Windows.MessageBox.Show(
                this,
                msg,
                Localizer.Get(lang, "ConfirmDeleteCharTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _previewCache.Clear();
            _host.DeleteCustomCharacterPack(pack.Manifest.Id);
        }
    }

    private void OnOpenCharsFolderClicked(object sender, RoutedEventArgs e) =>
        OpenDirectory(_host.UserCharactersDirectory);

    private void OnReloadPacksClicked(object sender, RoutedEventArgs e)
    {
        _previewCache.Clear();
        _host.ReloadCharacterPacks();
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents)
        {
            return;
        }

        MovementMode mode = ModePinnedRadio.IsChecked == true ? MovementMode.Pinned : MovementMode.FreeRoam;
        _host.SetMovementMode(mode);
    }

    private void OnBehaviorSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || !IsLoaded)
        {
            return;
        }

        UpdateSliderLabels();
        double speed = WalkSpeedSlider.Value;
        _host.UpdateSettings(s => s.WalkSpeedDipPerSec = speed);
    }

    private void OnActivityFrequencyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded || ActivityFreqCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        ActivityFrequency freq = item.Tag?.ToString() switch
        {
            "Relaxed" => ActivityFrequency.Relaxed,
            "Lively" => ActivityFrequency.Lively,
            _ => ActivityFrequency.Balanced
        };
        _host.UpdateSettings(s => s.ActivityFrequency = freq);
    }

    private void OnBehaviorToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded)
        {
            return;
        }

        bool gravity = GravityCheck.IsChecked == true;
        bool dialogues = DialoguesCheck.IsChecked == true;
        bool idleActions = IdleActionsCheck.IsChecked == true;
        bool wallClimb = WallClimbCheck.IsChecked == true;
        bool windowPerch = WindowPerchCheck.IsChecked == true;
        bool throwBounce = ThrowBounceCheck.IsChecked == true;
        bool cursorPlay = CursorPlayCheck.IsChecked == true;
        bool cursorControl = CursorControlCheck.IsChecked == true;
        bool audioVibe = AudioVibeCheck.IsChecked == true;
        _host.UpdateSettings(s =>
        {
            s.EnableGravity = gravity;
            s.EnableDialogues = dialogues;
            s.AllowIdleActions = idleActions;
            s.AllowWallClimb = wallClimb;
            s.PerchOnWindows = windowPerch;
            s.EnableThrowBounce = throwBounce;
            s.EnableCursorPlay = cursorPlay;
            s.EnableCursorControl = cursorControl;
            s.EnableAudioVibe = audioVibe;
        });
    }

    private void OnBreakChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded)
        {
            return;
        }

        bool enabled = BreakEnableCheck.IsChecked == true;
        bool resetSleep = BreakResetSleepCheck.IsChecked == true;
        BreakIntervalSlider.IsEnabled = enabled;
        _host.UpdateSettings(s =>
        {
            s.BreakReminderEnabled = enabled;
            s.ResetBreakOnSleep = resetSleep;
        });
        RefreshDiagnostics();
    }

    private void OnBreakIntervalChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || !IsLoaded)
        {
            return;
        }

        UpdateSliderLabels();
        int mins = (int)Math.Round(BreakIntervalSlider.Value);
        _host.UpdateSettings(s => s.BreakIntervalMinutes = mins);
        RefreshDiagnostics();
    }

    private void OnBreakPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int mins))
        {
            BreakIntervalSlider.Value = mins;
        }
    }

    private void OnTestBreakClicked(object sender, RoutedEventArgs e) => _host.TriggerBreakReminderNow();

    private void OnResetBreakClicked(object sender, RoutedEventArgs e)
    {
        _host.ResetBreakReminderTimer();
        RefreshDiagnostics();
    }

    private void UpdateFocusUi(AppLanguage lang)
    {
        FocusTimerSnapshot snap = _host.GetFocusSnapshot();
        PauseFocusBtn.IsEnabled = snap.IsActive;
        StopFocusBtn.IsEnabled = snap.IsActive;
        PauseFocusBtn.Content = Localizer.Get(lang, snap.IsPaused ? "BtnResumeTimer" : "BtnPauseTimer");

        if (!snap.IsActive)
        {
            FocusStatusText.Text = Localizer.Get(lang, "FocusStatusIdle");
            return;
        }

        TimeSpan rem = TimeSpan.FromSeconds(snap.RemainingSeconds);
        string remText = $"{rem:mm\\:ss}";
        string baseText = snap.Mode switch
        {
            FocusTimerMode.PomodoroFocus => string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Localizer.Get(lang, "FocusStatusPomodoroWork"),
                remText,
                snap.CompletedPomodoros),
            FocusTimerMode.PomodoroBreak => string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Localizer.Get(lang, "FocusStatusPomodoroBreak"),
                remText),
            _ => string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Localizer.Get(lang, "FocusStatusQuick"),
                remText) + (string.IsNullOrWhiteSpace(snap.Label) ? string.Empty : $" — \"{snap.Label}\"")
        };

        FocusStatusText.Text = snap.IsPaused
            ? baseText + Localizer.Get(lang, "FocusPausedSuffix")
            : baseText;
    }

    private void OnStartPomodoroClicked(object sender, RoutedEventArgs e)
    {
        _host.StartPomodoro(25, 5);
        RefreshDiagnostics();
    }

    private void OnQuickPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int mins))
        {
            _host.StartQuickReminder(mins);
            RefreshDiagnostics();
        }
    }

    private void OnQuickCustomClicked(object sender, RoutedEventArgs e)
    {
        QuickReminderDialog dlg = new(_host.Settings.Language) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _host.StartQuickReminder(dlg.SelectedMinutes, dlg.ReminderNote);
            RefreshDiagnostics();
        }
    }

    private void OnPauseFocusClicked(object sender, RoutedEventArgs e)
    {
        _host.ToggleFocusTimerPause();
        RefreshDiagnostics();
    }

    private void OnStopFocusClicked(object sender, RoutedEventArgs e)
    {
        _host.StopFocusTimer();
        RefreshDiagnostics();
    }

    private void OnDisplaySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || !IsLoaded)
        {
            return;
        }

        UpdateSliderLabels();
        double scale = ScaleSlider.Value;
        double opacity = OpacitySlider.Value;
        int maxFps = (int)Math.Round(MaxFpsSlider.Value);
        bool scaleChanged = Math.Abs(scale - _host.Settings.Scale) > 0.005;

        _host.UpdateSettings(s =>
        {
            s.Scale = scale;
            s.Opacity = opacity;
            s.MaxFps = maxFps;
        }, rebuildFrames: scaleChanged);
    }

    private void OnSystemToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded)
        {
            return;
        }

        bool clickThrough = ClickThroughCheck.IsChecked == true;
        bool hideFs = HideFullscreenCheck.IsChecked == true;
        bool startup = StartupCheck.IsChecked == true;
        _host.UpdateSettings(s =>
        {
            s.ClickThrough = clickThrough;
            s.HideOnFullscreen = hideFs;
            s.StartWithWindows = startup;
        });
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded || LanguageCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        string code = item.Tag?.ToString() ?? "vi";
        _host.UpdateSettings(s => s.LanguageCode = code);
    }

    private void OnOpenLogsClicked(object sender, RoutedEventArgs e) => OpenDirectory(_host.LogsDirectory);

    private void OnSummonClicked(object sender, RoutedEventArgs e) => _host.SummonToCenter();

    private static void OpenDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch failures.
        }
    }
}
