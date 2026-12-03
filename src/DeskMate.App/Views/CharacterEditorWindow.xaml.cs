using System.Drawing.Imaging;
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
using DeskMate.Platform.Windows.Importing;
using DeskMate.Platform.Windows.Lifecycle;
using DeskMate.Platform.Windows.Rendering;

namespace DeskMate.App.Views;

/// <summary>
/// Bilingual In-App Character Studio for assembling 6 animation groups and custom dialogues
/// from Animated GIFs, PNG sequences, and sprite sheets.
/// </summary>
public partial class CharacterEditorWindow : Window
{
    private readonly PetRuntimeHost _host;
    private readonly AppLanguage _lang;
    private readonly Dictionary<string, ImportedAnimationClip> _clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<BitmapImage>> _previewFramesCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _specialKeys = [];
    private readonly DispatcherTimer _previewTimer;

    private CharacterDialogueSet _dialogueVi = new();
    private CharacterDialogueSet _dialogueEn = new();
    private string _activeDialogueLang = "vi";

    private string _previewKey = "idle";
    private int _previewFrameIndex;
    private double _previewElapsedSeconds;
    private bool _idEditedManually;
    private bool _suppressUiEvents = true;

    /// <summary>Result character ID saved into the user library, if confirmed.</summary>
    public string? SavedCharacterId { get; private set; }

    public CharacterEditorWindow(PetRuntimeHost host, CharacterPackDescriptor? sourcePack = null)
    {
        _host = host;
        _lang = host.Settings.Language;
        _suppressUiEvents = true;

        InitializeComponent();
        ApplyThemeResources(DwmThemeHelper.IsWindowsDarkMode());

        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            DwmThemeHelper.ApplyTitleBarTheme(hwnd, DwmThemeHelper.IsWindowsDarkMode());
        };

        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _previewTimer.Tick += OnPreviewTick;
        Closed += OnEditorClosed;

        _suppressUiEvents = true;
        try
        {
            InitializeFromPackOrDefaults(sourcePack);
            ApplyLocalization(isEditing: sourcePack is not null);
            SelectTab(0);
            LoadDialogueEditorBoxes();
            RebuildAllSlotHosts();
        }
        finally
        {
            _suppressUiEvents = false;
        }

        FocusPreviewClip(_clips.ContainsKey("idle") ? "idle" : _clips.Keys.FirstOrDefault() ?? "idle");
        _previewTimer.Start();
    }

    private void OnEditorClosed(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        foreach (ImportedAnimationClip clip in _clips.Values)
        {
            clip.Dispose();
        }
        _clips.Clear();
        _previewFramesCache.Clear();
    }

    private void InitializeFromPackOrDefaults(CharacterPackDescriptor? sourcePack)
    {
        if (sourcePack is null)
        {
            NameBox.Text = "My Companion";
            IdBox.Text = CustomCharacterPackWriter.SanitizeCharacterId(NameBox.Text);
            RenderHintCombo.SelectedIndex = 0;
            DefaultScaleSlider.Value = 0.65;
            ScaleValueText.Text = "65%";
            AnchorYSlider.Value = 0.93;
            UpdateAnchorFloorLineVisual();
            DescViBox.Text = "Nhân vật đồng hành tùy chỉnh trên màn hình.";
            DescEnBox.Text = "Custom desktop companion character.";

            _dialogueVi = DialogueEngine.CreateStarterDialogueSet(AppLanguage.Vi);
            _dialogueEn = DialogueEngine.CreateStarterDialogueSet(AppLanguage.En);
            DialogueLangCombo.SelectedIndex = _lang == AppLanguage.En ? 1 : 0;
            _activeDialogueLang = _lang == AppLanguage.En ? "en" : "vi";
            return;
        }

        bool isUserPack = _host.IsUserCharacterPack(sourcePack);
        CharacterManifest m = sourcePack.Manifest;
        NameBox.Text = isUserPack ? m.Name : $"{m.Name} Custom";
        IdBox.Text = isUserPack ? m.Id : CustomCharacterPackWriter.SanitizeCharacterId($"{m.Id}-custom");
        _idEditedManually = true;

        RenderHintCombo.SelectedIndex = m.RenderHint == RenderHint.Pixel ? 1 : 0;
        DefaultScaleSlider.Value = Math.Clamp(m.DefaultScale, 0.35, 1.60);
        ScaleValueText.Text = $"{(int)Math.Round(DefaultScaleSlider.Value * 100)}%";
        AnchorYSlider.Value = Math.Clamp(m.Anchor.Y, 0.70, 1.00);
        UpdateAnchorFloorLineVisual();
        DescViBox.Text = m.DescriptionVi;
        DescEnBox.Text = m.DescriptionEn;

        foreach (string key in m.Animations.Keys)
        {
            ImportedAnimationClip? clip = AnimatedAssetImporter.TryExtractFromPack(sourcePack, key);
            if (clip is not null)
            {
                _clips[key] = clip;
            }
        }

        WalkAutoFlipCheck.IsChecked = !_clips.ContainsKey("walkLeft");
        ClimbAutoFlipCheck.IsChecked = !_clips.ContainsKey("climbLeft");

        IReadOnlyList<string> resolvedSpecials = m.GetSpecialClipKeys();
        IncludeActionInSpecialsCheck.IsChecked = resolvedSpecials.Contains("action", StringComparer.OrdinalIgnoreCase);

        foreach (string key in resolvedSpecials)
        {
            if (!string.Equals(key, "action", StringComparison.OrdinalIgnoreCase) && _clips.ContainsKey(key))
            {
                _specialKeys.Add(key);
            }
        }

        foreach (string key in _clips.Keys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (key.StartsWith("special", StringComparison.OrdinalIgnoreCase) &&
                !_specialKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                _specialKeys.Add(key);
            }
        }

        _dialogueVi = m.Dialogues.TryGetValue("vi", out CharacterDialogueSet? vi)
            ? CloneDialogueSet(vi)
            : DialogueEngine.CreateStarterDialogueSet(AppLanguage.Vi);
        _dialogueEn = m.Dialogues.TryGetValue("en", out CharacterDialogueSet? en)
            ? CloneDialogueSet(en)
            : DialogueEngine.CreateStarterDialogueSet(AppLanguage.En);

        DialogueLangCombo.SelectedIndex = _lang == AppLanguage.En ? 1 : 0;
        _activeDialogueLang = _lang == AppLanguage.En ? "en" : "vi";
    }

    private void ApplyLocalization(bool isEditing)
    {
        Title = Localizer.Get(_lang, isEditing ? "EditorTitleEdit" : "EditorTitleNew");
        EditorHeaderTitleText.Text = Title;
        EditorHeaderSubText.Text = _lang == AppLanguage.En
            ? "Supports Animated GIFs, multi-file PNG sequences & Sprite Sheets (auto-normalized to 256×256)."
            : "Hỗ trợ GIF động, chuỗi nhiều ảnh PNG & Sprite Sheet (tự động chuẩn hóa về khung 256×256).";

        TabAnimationsBtn.Content = Localizer.Get(_lang, "EditorTabAnimations");
        TabDialoguesBtn.Content = Localizer.Get(_lang, "EditorTabDialogues");
        PreviewTitleText.Text = Localizer.Get(_lang, "EditorPreviewTitle");
        PreviewFlipCheck.Content = Localizer.Get(_lang, "EditorPreviewFlipX");
        AnchorLabelText.Text = Localizer.Get(_lang, "EditorAnchorLabel");

        NameLabelText.Text = Localizer.Get(_lang, "EditorNameLabel");
        IdLabelText.Text = Localizer.Get(_lang, "EditorIdLabel");
        RenderHintLabelText.Text = Localizer.Get(_lang, "EditorRenderLabel");
        ScaleLabelText.Text = Localizer.Get(_lang, "EditorScaleLabel");
        DescViLabelText.Text = Localizer.Get(_lang, "EditorDescViLabel");
        DescEnLabelText.Text = Localizer.Get(_lang, "EditorDescEnLabel");

        Group1TitleText.Text = Localizer.Get(_lang, "EditorGroup1Title");
        Group1HintText.Text = Localizer.Get(_lang, "EditorGroup1Hint");
        WalkAutoFlipCheck.Content = Localizer.Get(_lang, "EditorAutoFlip");

        Group2TitleText.Text = Localizer.Get(_lang, "EditorGroup2Title");
        Group2HintText.Text = Localizer.Get(_lang, "EditorGroup2Hint");

        Group3TitleText.Text = Localizer.Get(_lang, "EditorGroup3Title");
        Group3HintText.Text = Localizer.Get(_lang, "EditorGroup3Hint");
        ClimbAutoFlipCheck.Content = Localizer.Get(_lang, "EditorAutoFlip");

        Group4TitleText.Text = Localizer.Get(_lang, "EditorGroup4Title");
        Group4HintText.Text = Localizer.Get(_lang, "EditorGroup4Hint");

        Group5TitleText.Text = Localizer.Get(_lang, "EditorGroup5Title");
        Group5HintText.Text = Localizer.Get(_lang, "EditorGroup5Hint");
        IncludeActionInSpecialsCheck.Content = Localizer.Get(_lang, "EditorIncludeActionInSpecials");

        Group6TitleText.Text = Localizer.Get(_lang, "EditorGroup6Title");
        Group6HintText.Text = Localizer.Get(_lang, "EditorGroup6Hint");
        AddSpecialBtn.Content = Localizer.Get(_lang, "EditorBtnAddSpecial");
        AdvancedSlotsExpander.Header = Localizer.Get(_lang, "EditorAdvancedTitle");

        FillTrendyDialoguesBtn.Content = Localizer.Get(_lang, "EditorBtnFillTrendy");
        DialogueHintText.Text = Localizer.Get(_lang, "EditorDialogueHint");
        DlgGreetLabel.Text = _lang == AppLanguage.En ? "Greeting (on startup / character switch)" : "Chào hỏi (lúc mở app / chọn nhân vật)";
        DlgClickLabel.Text = _lang == AppLanguage.En ? "Single Click" : "Khi chạm 1 lần";
        DlgPetLabel.Text = _lang == AppLanguage.En ? "Double Click & Head Pats" : "Khi click 2 lần / xoa đầu";
        DlgDragLabel.Text = _lang == AppLanguage.En ? "While Dragging" : "Khi đang kéo chuột";
        DlgIdleLabel.Text = _lang == AppLanguage.En ? "Idle Chatter (spontaneous quotes)" : "Nói vu vơ (thoại ngẫu nhiên)";
        DlgBreakLabel.Text = _lang == AppLanguage.En ? "Break Reminder (use {minutes})" : "Nhắc nghỉ ngơi (dùng {minutes})";

        CancelBtn.Content = Localizer.Get(_lang, "EditorBtnCancel");
        SaveBtn.Content = Localizer.Get(_lang, "EditorBtnSave");
    }

    private void RebuildAllSlotHosts()
    {
        WalkSlotsHost.Children.Clear();
        if (WalkAutoFlipCheck.IsChecked == true)
        {
            WalkSlotsHost.Children.Add(BuildClipSlotCard("walk", _lang == AppLanguage.En ? "Walk (Auto-flipped)" : "Di chuyển (Tự lật trái/phải)", required: false));
        }
        else
        {
            WalkSlotsHost.Children.Add(BuildClipSlotCard("walk", _lang == AppLanguage.En ? "Move Right" : "Di chuyển phải", required: false));
            WalkSlotsHost.Children.Add(BuildClipSlotCard("walkLeft", _lang == AppLanguage.En ? "Move Left (No flip)" : "Di chuyển trái (Không lật)", required: false));
        }

        RestSlotsHost.Children.Clear();
        RestSlotsHost.Children.Add(BuildClipSlotCard("idle", _lang == AppLanguage.En ? "Main Rest / Idle *" : "Nghỉ chính / Đứng yên (Bắt buộc) *", required: true));
        RestSlotsHost.Children.Add(BuildClipSlotCard("sit", _lang == AppLanguage.En ? "Sitting (Optional)" : "Ngồi nghỉ (Tùy chọn)", required: false));
        RestSlotsHost.Children.Add(BuildClipSlotCard("sleep", _lang == AppLanguage.En ? "Sleeping (Optional)" : "Ngủ (Tùy chọn)", required: false));

        ClimbSlotsHost.Children.Clear();
        if (ClimbAutoFlipCheck.IsChecked == true)
        {
            ClimbSlotsHost.Children.Add(BuildClipSlotCard("climb", _lang == AppLanguage.En ? "Climb Wall (Auto-flipped)" : "Trèo cạnh màn hình (Tự lật)", required: false));
        }
        else
        {
            ClimbSlotsHost.Children.Add(BuildClipSlotCard("climb", _lang == AppLanguage.En ? "Climb Right Edge" : "Trèo cạnh phải", required: false));
            ClimbSlotsHost.Children.Add(BuildClipSlotCard("climbLeft", _lang == AppLanguage.En ? "Climb Left Edge (No flip)" : "Trèo cạnh trái (Không lật)", required: false));
        }

        SingleClickSlotsHost.Children.Clear();
        SingleClickSlotsHost.Children.Add(BuildClipSlotCard("happy", _lang == AppLanguage.En ? "Single Click / Petting" : "Chạm 1 lần / Xoa đầu", required: false));

        DoubleClickSlotsHost.Children.Clear();
        DoubleClickSlotsHost.Children.Add(BuildClipSlotCard("action", _lang == AppLanguage.En ? "Double Click Trick" : "Click 2 lần", required: false));

        SpecialSlotsHost.Children.Clear();
        if (_specialKeys.Count == 0)
        {
            SpecialSlotsHost.Children.Add(new TextBlock
            {
                Text = _lang == AppLanguage.En
                    ? "No extra special clips added yet. Click '+ Add Special Animation' to add GIFs or sequences."
                    : "Chưa có hoạt ảnh đặc biệt nào. Bấm '+ Thêm hoạt ảnh đặc biệt' để nạp thêm nhiều GIF/PNG.",
                FontSize = 12,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            });
        }
        else
        {
            for (int i = 0; i < _specialKeys.Count; i++)
            {
                string spKey = _specialKeys[i];
                SpecialSlotsHost.Children.Add(BuildClipSlotCard(spKey, $"{(_lang == AppLanguage.En ? "Special" : "Đặc biệt")} #{i + 1} ({spKey})", required: false, isSpecialListItem: true));
            }
        }

        AdvancedSlotsHost.Children.Clear();
        AdvancedSlotsHost.Children.Add(BuildClipSlotCard("drag", _lang == AppLanguage.En ? "Being Dragged" : "Khi bị kéo chuột", required: false));
        AdvancedSlotsHost.Children.Add(BuildClipSlotCard("fall", _lang == AppLanguage.En ? "Falling" : "Khi rơi xuống", required: false));
        AdvancedSlotsHost.Children.Add(BuildClipSlotCard("surprised", _lang == AppLanguage.En ? "Startled (Woken up)" : "Giật mình (Bị đánh thức)", required: false));
        AdvancedSlotsHost.Children.Add(BuildClipSlotCard("wave", _lang == AppLanguage.En ? "Break Reminder Wave" : "Vẫy tay nhắc nghỉ ngơi", required: false));
    }

    private UIElement BuildClipSlotCard(string clipKey, string title, bool required, bool isSpecialListItem = false)
    {
        bool hasClip = _clips.TryGetValue(clipKey, out ImportedAnimationClip? clip) && clip.Frames.Count > 0;

        Border rowCard = new()
        {
            Background = (System.Windows.Media.Brush)FindResource("SidebarBgBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource(hasClip ? "AccentSoftBrush" : "CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8)
        };

        Grid grid = new();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Border thumbBox = new()
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(7),
            Background = (System.Windows.Media.Brush)FindResource("CardBgBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (hasClip && clip is not null)
        {
            List<BitmapImage> frames = GetOrBuildPreviewFrames(clipKey, clip);
            if (frames.Count > 0)
            {
                thumbBox.Child = new System.Windows.Controls.Image
                {
                    Source = frames[0],
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(2)
                };
            }
        }
        Grid.SetColumn(thumbBox, 0);
        grid.Children.Add(thumbBox);

        StackPanel meta = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
        meta.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13
        });

        string subtitle = hasClip && clip is not null
            ? $"{clip.Frames.Count} frames • {clip.TotalDurationSeconds:F1}s • {clip.Fps:0.#} FPS  ({clip.SourceSummary})"
            : (required
                ? (_lang == AppLanguage.En ? "Missing — import GIF/PNG required" : "Chưa có — bắt buộc chọn ảnh/GIF")
                : Localizer.Get(_lang, "EditorEmptyFallback"));

        meta.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
        });

        if (hasClip && clip is not null)
        {
            StackPanel timingRow = new() { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            timingRow.Children.Add(new TextBlock
            {
                Text = "FPS:",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0),
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush")
            });

            System.Windows.Controls.TextBox fpsBox = new()
            {
                Text = clip.Fps.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                Width = 44,
                Height = 22,
                FontSize = 11.5,
                Padding = new Thickness(4, 1, 4, 1),
                Margin = new Thickness(0, 0, 10, 0)
            };
            fpsBox.LostFocus += (_, _) => ApplySlotFpsEdit(clipKey, fpsBox.Text);
            timingRow.Children.Add(fpsBox);

            System.Windows.Controls.CheckBox loopCheck = new()
            {
                Content = "Loop",
                IsChecked = clip.Loop,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
            };
            loopCheck.Checked += (_, _) => { clip.Loop = true; FocusPreviewClip(clipKey); };
            loopCheck.Unchecked += (_, _) => { clip.Loop = false; FocusPreviewClip(clipKey); };
            timingRow.Children.Add(loopCheck);
            meta.Children.Add(timingRow);
        }

        Grid.SetColumn(meta, 1);
        grid.Children.Add(meta);

        StackPanel actions = new() { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        if (hasClip)
        {
            System.Windows.Controls.Button previewBtn = new()
            {
                Content = Localizer.Get(_lang, "EditorBtnPreview"),
                Style = (Style)FindResource("SecondaryButtonStyle"),
                Margin = new Thickness(0, 0, 4, 0)
            };
            previewBtn.Click += (_, _) => FocusPreviewClip(clipKey);
            actions.Children.Add(previewBtn);
        }

        System.Windows.Controls.Button importBtn = new()
        {
            Content = Localizer.Get(_lang, "EditorBtnImport"),
            Style = (Style)FindResource("PrimaryButtonStyle"),
            Margin = new Thickness(0, 0, 4, 0)
        };
        importBtn.Click += (_, _) => ImportIntoSlot(clipKey, isSpecialListItem: false);
        actions.Children.Add(importBtn);

        if (hasClip || isSpecialListItem)
        {
            System.Windows.Controls.Button clearBtn = new()
            {
                Content = Localizer.Get(_lang, "EditorBtnClear"),
                Style = (Style)FindResource("SecondaryButtonStyle")
            };
            clearBtn.Click += (_, _) => ClearSlot(clipKey, removeFromSpecialList: isSpecialListItem);
            actions.Children.Add(clearBtn);
        }

        Grid.SetColumn(actions, 2);
        grid.Children.Add(actions);
        rowCard.Child = grid;
        return rowCard;
    }

    private void ApplySlotFpsEdit(string clipKey, string rawText)
    {
        if (!_clips.TryGetValue(clipKey, out ImportedAnimationClip? clip))
        {
            return;
        }

        if (!double.TryParse(rawText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsedFps))
        {
            return;
        }

        double newFps = Math.Clamp(parsedFps, 0.5, 60.0);
        if (Math.Abs(newFps - clip.Fps) < 0.05)
        {
            return;
        }

        if (clip.FrameDurationsMs is { Count: > 0 } durations)
        {
            double ratio = clip.Fps / newFps;
            for (int i = 0; i < durations.Count; i++)
            {
                durations[i] = Math.Clamp((int)Math.Round(durations[i] * ratio), 16, 10000);
            }
        }

        clip.Fps = Math.Round(newFps, 1);
        RebuildAllSlotHosts();
        FocusPreviewClip(clipKey);
    }

    private void ImportIntoSlot(string clipKey, bool isSpecialListItem)
    {
        Microsoft.Win32.OpenFileDialog dlg = new()
        {
            Title = _lang == AppLanguage.En
                ? "Select Animated GIF, Sprite Sheet, or Frame Sequence"
                : "Chọn GIF động, Sprite Sheet, hoặc nhiều ảnh PNG",
            Filter = "Animations & Images (*.gif;*.png;*.jpg;*.jpeg;*.bmp)|*.gif;*.png;*.jpg;*.jpeg;*.bmp|All files (*.*)|*.*",
            Multiselect = true
        };

        if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0)
        {
            return;
        }

        ValidationBannerText.Text = string.Empty;
        RenderHint renderHint = GetSelectedRenderHint();
        bool allowFlipX = !clipKey.Equals("walkLeft", StringComparison.OrdinalIgnoreCase) &&
                          !clipKey.Equals("climbLeft", StringComparison.OrdinalIgnoreCase);

        try
        {
            ImportedAnimationClip imported;
            if (dlg.FileNames.Length > 1)
            {
                imported = AnimatedAssetImporter.ImportFromImageSequence(dlg.FileNames, renderHint, fps: 12.0, loop: true, allowFlipX: allowFlipX);
            }
            else
            {
                string singleFile = dlg.FileNames[0];
                int cols = 1;
                int rows = 1;

                if (!singleFile.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
                {
                    (int sugCols, int sugRows) = AnimatedAssetImporter.SuggestSpriteGrid(singleFile);
                    (int Width, int Height)? dims = SpriteFrameCache.ProbeImageDimensions(singleFile);
                    if (sugCols > 1 || (dims is not null && dims.Value.Width >= dims.Value.Height * 1.45))
                    {
                        if (!TryPromptSpriteGrid(dims?.Width ?? 0, dims?.Height ?? 0, Math.Max(1, sugCols), Math.Max(1, sugRows), out cols, out rows))
                        {
                            return;
                        }
                    }
                }

                imported = AnimatedAssetImporter.ImportFromFile(singleFile, renderHint, columns: cols, rows: rows, defaultFps: 12.0, loop: true, allowFlipX: allowFlipX);
            }

            if (_clips.TryGetValue(clipKey, out ImportedAnimationClip? existing))
            {
                existing.Dispose();
            }

            _clips[clipKey] = imported;
            _previewFramesCache.Remove(clipKey);

            if (isSpecialListItem && !_specialKeys.Contains(clipKey, StringComparer.OrdinalIgnoreCase))
            {
                _specialKeys.Add(clipKey);
            }

            RebuildAllSlotHosts();
            FocusPreviewClip(clipKey);
        }
        catch (Exception ex)
        {
            ValidationBannerText.Text = ex.Message;
        }
    }

    private bool TryPromptSpriteGrid(int imgWidth, int imgHeight, int initialCols, int initialRows, out int cols, out int rows)
    {
        cols = initialCols;
        rows = initialRows;

        Window prompt = new()
        {
            Title = Localizer.Get(_lang, "EditorBtnSliceSheet"),
            Owner = this,
            Width = 340,
            Height = 230,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush)FindResource("AppBgBrush"),
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush")
        };

        StackPanel root = new() { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = _lang == AppLanguage.En
                ? $"Detected image ({imgWidth}×{imgHeight} px). Split as sprite grid (use 1×1 for single static image):"
                : $"Ảnh có kích thước {imgWidth}×{imgHeight} px. Cắt lưới khung hình (nhập 1×1 nếu là 1 ảnh tĩnh):",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        Grid inputs = new() { Margin = new Thickness(0, 0, 0, 14) };
        inputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        inputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        StackPanel colPanel = new();
        colPanel.Children.Add(new TextBlock { Text = _lang == AppLanguage.En ? "Columns" : "Số cột", Margin = new Thickness(0, 0, 0, 4) });
        System.Windows.Controls.TextBox colsBox = new() { Text = initialCols.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        colPanel.Children.Add(colsBox);
        Grid.SetColumn(colPanel, 0);
        inputs.Children.Add(colPanel);

        StackPanel rowPanel = new();
        rowPanel.Children.Add(new TextBlock { Text = _lang == AppLanguage.En ? "Rows" : "Số hàng", Margin = new Thickness(0, 0, 0, 4) });
        System.Windows.Controls.TextBox rowsBox = new() { Text = initialRows.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        rowPanel.Children.Add(rowsBox);
        Grid.SetColumn(rowPanel, 2);
        inputs.Children.Add(rowPanel);

        root.Children.Add(inputs);

        StackPanel btns = new() { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        System.Windows.Controls.Button cancelBtn = new()
        {
            Content = Localizer.Get(_lang, "EditorBtnCancel"),
            Style = (Style)FindResource("SecondaryButtonStyle"),
            Margin = new Thickness(0, 0, 8, 0)
        };
        cancelBtn.Click += (_, _) => { prompt.DialogResult = false; prompt.Close(); };

        System.Windows.Controls.Button okBtn = new()
        {
            Content = "OK",
            Style = (Style)FindResource("PrimaryButtonStyle"),
            MinWidth = 76
        };
        okBtn.Click += (_, _) => { prompt.DialogResult = true; prompt.Close(); };

        btns.Children.Add(cancelBtn);
        btns.Children.Add(okBtn);
        root.Children.Add(btns);
        prompt.Content = root;

        if (prompt.ShowDialog() != true)
        {
            return false;
        }

        int.TryParse(colsBox.Text, out int c);
        int.TryParse(rowsBox.Text, out int r);
        cols = Math.Clamp(c < 1 ? 1 : c, 1, 64);
        rows = Math.Clamp(r < 1 ? 1 : r, 1, 32);
        return true;
    }

    private void ClearSlot(string clipKey, bool removeFromSpecialList)
    {
        if (_clips.Remove(clipKey, out ImportedAnimationClip? existing))
        {
            existing.Dispose();
        }
        _previewFramesCache.Remove(clipKey);

        if (removeFromSpecialList)
        {
            _specialKeys.RemoveAll(k => string.Equals(k, clipKey, StringComparison.OrdinalIgnoreCase));
        }

        RebuildAllSlotHosts();
        if (string.Equals(_previewKey, clipKey, StringComparison.OrdinalIgnoreCase))
        {
            FocusPreviewClip(_clips.ContainsKey("idle") ? "idle" : _clips.Keys.FirstOrDefault() ?? "idle");
        }
    }

    private void OnAddSpecialClicked(object sender, RoutedEventArgs e)
    {
        int nextIdx = 1;
        string candidate;
        do
        {
            candidate = $"special_{nextIdx++}";
        }
        while (_clips.ContainsKey(candidate) || _specialKeys.Contains(candidate, StringComparer.OrdinalIgnoreCase));

        ImportIntoSlot(candidate, isSpecialListItem: true);
    }

    private void FocusPreviewClip(string clipKey)
    {
        _previewKey = clipKey;
        _previewFrameIndex = 0;
        _previewElapsedSeconds = 0;
        UpdatePreviewVisual();
    }

    private void OnPreviewTick(object? sender, EventArgs e)
    {
        if (!_clips.TryGetValue(_previewKey, out ImportedAnimationClip? clip) || clip.Frames.Count == 0)
        {
            return;
        }

        if (clip.Frames.Count == 1)
        {
            return;
        }

        _previewElapsedSeconds += 0.033;
        double currentFrameSec = clip.FrameDurationsMs is { Count: > 0 } durations && durations.Count == clip.Frames.Count
            ? Math.Clamp(durations[_previewFrameIndex], 16, 10000) / 1000.0
            : 1.0 / Math.Clamp(clip.Fps, 0.5, 60.0);

        if (_previewElapsedSeconds >= currentFrameSec)
        {
            _previewElapsedSeconds -= currentFrameSec;
            _previewFrameIndex = (_previewFrameIndex + 1) % clip.Frames.Count;
            UpdatePreviewVisual();
        }
    }

    private void UpdatePreviewVisual()
    {
        if (!_clips.TryGetValue(_previewKey, out ImportedAnimationClip? clip) || clip.Frames.Count == 0)
        {
            LivePreviewImage.Source = null;
            PreviewStatusText.Text = _lang == AppLanguage.En ? "No animation selected." : "Chưa có hoạt ảnh để xem.";
            return;
        }

        List<BitmapImage> frames = GetOrBuildPreviewFrames(_previewKey, clip);
        int idx = Math.Clamp(_previewFrameIndex, 0, Math.Max(0, frames.Count - 1));
        LivePreviewImage.Source = frames.Count > 0 ? frames[idx] : null;
        LivePreviewScale.ScaleX = (PreviewFlipCheck.IsChecked == true && clip.AllowFlipX) ? -1 : 1;
        PreviewStatusText.Text = $"{_previewKey}: frame {idx + 1}/{clip.Frames.Count} • {clip.TotalDurationSeconds:F2}s";
    }

    private List<BitmapImage> GetOrBuildPreviewFrames(string clipKey, ImportedAnimationClip clip)
    {
        if (_previewFramesCache.TryGetValue(clipKey, out List<BitmapImage>? cached) && cached.Count == clip.Frames.Count)
        {
            return cached;
        }

        List<BitmapImage> converted = new(clip.Frames.Count);
        foreach (Bitmap bmp in clip.Frames)
        {
            using MemoryStream ms = new();
            bmp.Save(ms, ImageFormat.Png);
            ms.Position = 0;

            BitmapImage img = new();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            converted.Add(img);
        }

        _previewFramesCache[clipKey] = converted;
        return converted;
    }

    private void OnWalkModeToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        if (_clips.TryGetValue("walk", out ImportedAnimationClip? walk))
        {
            walk.AllowFlipX = WalkAutoFlipCheck.IsChecked == true;
        }
        RebuildAllSlotHosts();
    }

    private void OnClimbModeToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        if (_clips.TryGetValue("climb", out ImportedAnimationClip? climb))
        {
            climb.AllowFlipX = ClimbAutoFlipCheck.IsChecked == true;
        }
        RebuildAllSlotHosts();
    }

    private void OnPreviewFlipChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        UpdatePreviewVisual();
    }

    private void OnNameBoxChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded || _idEditedManually)
        {
            return;
        }

        _suppressUiEvents = true;
        IdBox.Text = CustomCharacterPackWriter.SanitizeCharacterId(NameBox.Text);
        _suppressUiEvents = false;
    }

    private void OnIdBoxEdited(object sender, TextChangedEventArgs e)
    {
        if (!_suppressUiEvents && IsLoaded)
        {
            _idEditedManually = true;
        }
    }

    private void OnRenderHintChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || !IsLoaded) return;
        LivePreviewImage.SetValue(RenderOptions.BitmapScalingModeProperty,
            GetSelectedRenderHint() == RenderHint.Pixel ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
    }

    private void OnScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || !IsInitialized) return;
        if (ScaleValueText is not null)
        {
            ScaleValueText.Text = $"{(int)Math.Round(DefaultScaleSlider.Value * 100)}%";
        }
    }

    private void OnAnchorYChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressUiEvents || !IsInitialized) return;
        UpdateAnchorFloorLineVisual();
    }

    internal void UpdateAnchorFloorLineVisual()
    {
        if (AnchorYSlider is null || PreviewFloorLine is null || AnchorValueText is null)
        {
            return;
        }

        double yRatio = Math.Clamp(AnchorYSlider.Value, 0.70, 1.00);
        double topPx = Math.Clamp(Math.Round(yRatio * 168.0) - 1.0, 0.0, 166.0);
        PreviewFloorLine.Margin = new Thickness(0, topPx, 0, 0);
        AnchorValueText.Text = $"{yRatio:0.000}";
    }

    private RenderHint GetSelectedRenderHint() =>
        RenderHintCombo.SelectedIndex == 1 ? RenderHint.Pixel : RenderHint.Smooth;

    private void OnTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out int tab))
        {
            SelectTab(tab);
        }
    }

    private void SelectTab(int index)
    {
        AnimationsPage.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        DialoguesPage.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;

        System.Windows.Media.Brush activeBg = (System.Windows.Media.Brush)FindResource("AccentSoftBrush");
        System.Windows.Media.Brush cardBg = (System.Windows.Media.Brush)FindResource("CardBgBrush");
        TabAnimationsBtn.Background = index == 0 ? activeBg : cardBg;
        TabDialoguesBtn.Background = index == 1 ? activeBg : cardBg;
    }

    private void OnDialogueLangChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || DialogueLangCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }

        CommitDialogueEditorBoxes();
        _activeDialogueLang = item.Tag?.ToString() == "en" ? "en" : "vi";
        LoadDialogueEditorBoxes();
    }

    private void OnFillTrendyDialoguesClicked(object sender, RoutedEventArgs e)
    {
        CharacterDialogueSet starter = DialogueEngine.CreateStarterDialogueSet(_activeDialogueLang == "en" ? AppLanguage.En : AppLanguage.Vi);
        if (_activeDialogueLang == "en")
        {
            _dialogueEn = starter;
        }
        else
        {
            _dialogueVi = starter;
        }

        LoadDialogueEditorBoxes();
    }

    private void CommitDialogueEditorBoxes()
    {
        CharacterDialogueSet target = new()
        {
            Greet = ParseLines(DlgGreetBox.Text),
            Click = ParseLines(DlgClickBox.Text),
            Pet = ParseLines(DlgPetBox.Text),
            Drag = ParseLines(DlgDragBox.Text),
            Idle = ParseLines(DlgIdleBox.Text),
            BreakReminder = ParseLines(DlgBreakBox.Text)
        };

        if (_activeDialogueLang == "en")
        {
            _dialogueEn = target;
        }
        else
        {
            _dialogueVi = target;
        }
    }

    private void LoadDialogueEditorBoxes()
    {
        CharacterDialogueSet active = _activeDialogueLang == "en" ? _dialogueEn : _dialogueVi;
        DlgGreetBox.Text = string.Join(Environment.NewLine, active.Greet);
        DlgClickBox.Text = string.Join(Environment.NewLine, active.Click);
        DlgPetBox.Text = string.Join(Environment.NewLine, active.Pet);
        DlgDragBox.Text = string.Join(Environment.NewLine, active.Drag);
        DlgIdleBox.Text = string.Join(Environment.NewLine, active.Idle);
        DlgBreakBox.Text = string.Join(Environment.NewLine, active.BreakReminder);
    }

    private void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        ValidationBannerText.Text = string.Empty;
        CommitDialogueEditorBoxes();

        if (!_clips.ContainsKey("idle"))
        {
            ValidationBannerText.Text = Localizer.Get(_lang, "EditorRequiredIdle");
            SelectTab(0);
            return;
        }

        CustomCharacterPackRequest request = new()
        {
            Id = IdBox.Text,
            Name = NameBox.Text,
            Author = "User",
            Version = "1.0.0",
            DescriptionVi = DescViBox.Text,
            DescriptionEn = DescEnBox.Text,
            RenderHint = GetSelectedRenderHint(),
            DefaultScale = DefaultScaleSlider.Value,
            AnchorY = Math.Round(AnchorYSlider.Value, 4)
        };

        foreach ((string key, ImportedAnimationClip clip) in _clips)
        {
            if (string.Equals(key, "walkLeft", StringComparison.OrdinalIgnoreCase) && WalkAutoFlipCheck.IsChecked == true)
            {
                continue;
            }

            if (string.Equals(key, "climbLeft", StringComparison.OrdinalIgnoreCase) && ClimbAutoFlipCheck.IsChecked == true)
            {
                continue;
            }

            ImportedAnimationClip copy = clip.Clone();
            if (string.Equals(key, "walk", StringComparison.OrdinalIgnoreCase))
            {
                copy.AllowFlipX = WalkAutoFlipCheck.IsChecked == true;
            }
            else if (string.Equals(key, "climb", StringComparison.OrdinalIgnoreCase))
            {
                copy.AllowFlipX = ClimbAutoFlipCheck.IsChecked == true;
            }

            request.Clips[key] = copy;
        }

        if (IncludeActionInSpecialsCheck.IsChecked == true && request.Clips.ContainsKey("action"))
        {
            request.Specials.Add("action");
        }

        foreach (string sp in _specialKeys)
        {
            if (request.Clips.ContainsKey(sp))
            {
                request.Specials.Add(sp);
            }
        }

        request.Dialogues["vi"] = _dialogueVi;
        request.Dialogues["en"] = _dialogueEn;

        DeskMate.Core.Validation.ValidationResult result = _host.SaveCustomCharacterPack(request, selectAfterSave: true);
        foreach (ImportedAnimationClip clip in request.Clips.Values)
        {
            clip.Dispose();
        }

        if (!result.IsValid || result.Descriptor is null)
        {
            ValidationBannerText.Text = string.Join(" ", result.Errors);
            return;
        }

        SavedCharacterId = result.Descriptor.Manifest.Id;
        DialogResult = true;
        Close();
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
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

    private static List<string> ParseLines(string text) =>
        (text ?? string.Empty)
            .Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries)
            .Select(static line => line.Trim())
            .Where(static line => line.Length > 0)
            .ToList();

    private static CharacterDialogueSet CloneDialogueSet(CharacterDialogueSet src) => new()
    {
        Greet = [.. src.Greet],
        Click = [.. src.Click],
        Pet = [.. src.Pet],
        Drag = [.. src.Drag],
        Idle = [.. src.Idle],
        BreakReminder = [.. src.BreakReminder]
    };
}
