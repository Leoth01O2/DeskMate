using System.Diagnostics;
using System.IO;
using DeskMate.App.Infrastructure;
using DeskMate.App.Localization;
using DeskMate.Core.Engine;
using DeskMate.Core.Models;
using DeskMate.Core.Services;
using DeskMate.Core.Validation;
using DeskMate.Platform.Windows.Importing;
using DeskMate.Platform.Windows.Lifecycle;
using DeskMate.Platform.Windows.Rendering;
using DeskMate.Platform.Windows.Services;

namespace DeskMate.App.Host;

/// <summary>
/// Live performance and state snapshot exposed to the Diagnostics page.
/// </summary>
public sealed record DiagnosticsSnapshot(
    double WorkingSetMb,
    double CpuPercent,
    uint GdiHandles,
    PetState ActiveState,
    string ActiveClipKey,
    double PositionX,
    double PositionY,
    string MonitorName,
    double DpiScale,
    double SecondsUntilBreak,
    bool IsHiddenByFullscreen,
    IReadOnlyList<string> PackWarnings);

/// <summary>
/// Coordinates the Win32 layered pet renderer, simulation FSM, break reminder, dialogue bubbles, and settings persistence.
/// </summary>
public sealed class PetRuntimeHost : IDisposable
{
    private readonly AppLogger _logger;
    private readonly ISettingsStore _settingsStore;
    private readonly WindowsScreenService _screenService;
    private readonly WindowsEnvironmentMonitor _envMonitor;
    private readonly DialogueEngine _dialogueEngine;
    private readonly BreakReminderService _breakReminder = new();
    private readonly FocusTimerService _focusTimer = new();
    private readonly WindowsAudioMeter _audioMeter = new();
    private readonly SpriteFrameCache _frameCache = new();
    private readonly LayeredSpriteWindow _petWindow;
    private readonly LayeredBubbleWindow _bubbleWindow;
    private readonly HighPrecisionTimerController _timerPrecision = new();
    private readonly CancellationTokenSource _cts = new();

    private readonly string _builtInCharsDir;
    private readonly string _userCharsDir;

    private AppSettings _settings;
    private List<CharacterPackDescriptor> _characters = [];
    private List<string> _packWarnings = [];
    private CharacterPackDescriptor _activeCharacter;
    private PetStateMachine _fsm;
    private MonitorDescriptor _activeMonitor;

    private string? _lastRenderedKey;
    private int _lastRenderedX = int.MinValue;
    private int _lastRenderedY = int.MinValue;
    private bool _lastFlip;
    private int _lastRotationBucket;
    private double _lastOpacity = -1;

    private double _bubbleRemainingSeconds;
    private BubblePromptKind _bubblePromptKind;
    private string? _lastQuickReminderLabel;
    private FocusTimerEvent? _deferredFocusEvent;
    private IReadOnlyList<WindowPlatformInfo> _windowInfos = [];
    private bool _hasLastCursorPos;
    private int _lastCursorX;
    private int _lastCursorY;
    private double _recentWindowRideBoostSec;
    private bool _hiddenByFullscreen;
    private double _fullscreenCheckAccum;
    private double _dragLastCursorTime;
    private readonly Stopwatch _wallClock = Stopwatch.StartNew();
    private double _lastStepWallSec;
    private TimeSpan _lastCpuTime;
    private double _lastCpuSampleWallSec;
    private double _cachedCpuPercent;
    private int _framesPresentedThisSec;
    private double _fpsSampleAccum;
    private int _measuredPresentFps;
    private bool _disposed;

    public event Action? StateOrSettingsChanged;

    public AppSettings Settings => _settings;
    public IReadOnlyList<CharacterPackDescriptor> Characters => _characters;
    public CharacterPackDescriptor ActiveCharacter => _activeCharacter;
    public string UserCharactersDirectory => _userCharsDir;
    public string BuiltInCharactersDirectory => _builtInCharsDir;
    public string LogsDirectory => _logger.LogsDirectory;
    public int MeasuredPresentFps => _measuredPresentFps;

    public PetRuntimeHost(AppLogger logger, string? appDataDirectoryOverride = null)
    {
        _logger = logger;

        string appDataDir = string.IsNullOrWhiteSpace(appDataDirectoryOverride)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskMate")
            : appDataDirectoryOverride;
        _settingsStore = new JsonSettingsStore(Path.Combine(appDataDir, "settings.json"));
        _builtInCharsDir = Path.Combine(AppContext.BaseDirectory, "assets", "characters");
        _userCharsDir = Path.Combine(appDataDir, "characters");
        Directory.CreateDirectory(_userCharsDir);

        _settings = _settingsStore.Load();
        _settings.StartWithWindows = WindowsStartupManager.IsEnabled();

        _screenService = new WindowsScreenService();
        _envMonitor = new WindowsEnvironmentMonitor();
        _dialogueEngine = new DialogueEngine(new SystemClock(), new SystemRandomSource());

        ReloadCharacterPacks(initialLoad: true);
        _activeCharacter = ResolveActiveCharacter(_settings.ActiveCharacterId);
        _settings.ActiveCharacterId = _activeCharacter.Manifest.Id;

        _activeMonitor = _settings.HasSavedPosition
            ? _screenService.GetMonitorAt((int)Math.Round(_settings.SavedX), (int)Math.Round(_settings.SavedY))
            : _screenService.GetMonitors().First(m => m.IsPrimary);

        _fsm = new PetStateMachine(_activeCharacter.Manifest, _settings, _activeMonitor, new SystemRandomSource());
        _breakReminder.Configure(_settings.BreakReminderEnabled, _settings.BreakIntervalMinutes, _settings.ResetBreakOnSleep);

        _petWindow = new LayeredSpriteWindow();
        _bubbleWindow = new LayeredBubbleWindow();

        WireEvents();
        RebuildFrameCache();
        _petWindow.SetClickThrough(_settings.ClickThrough);
        PresentCurrentPose(force: true);
    }

    public event Action<int, int>? PetRightClicked;

    public void Start()
    {
        _lastStepWallSec = _wallClock.Elapsed.TotalSeconds;
        using (Process p = Process.GetCurrentProcess())
        {
            _lastCpuTime = p.TotalProcessorTime;
        }
        _lastCpuSampleWallSec = _lastStepWallSec;

        ShowGreetingBubble();
        _ = RunAdaptiveLoopAsync(_cts.Token);
    }

    public void ReloadCharacterPacks(bool initialLoad = false)
    {
        List<CharacterPackDescriptor> merged = [];
        List<string> warnings = [];

        foreach (string dir in new[] { _builtInCharsDir, _userCharsDir })
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            JsonCharacterRepository repo = new(dir, SpriteFrameCache.ProbeImageDimensions);
            IReadOnlyList<CharacterPackDescriptor> loaded = repo.LoadAll(out IReadOnlyList<string> repoWarnings);
            warnings.AddRange(repoWarnings);

            foreach (CharacterPackDescriptor pack in loaded)
            {
                int existingIndex = merged.FindIndex(p => string.Equals(p.Manifest.Id, pack.Manifest.Id, StringComparison.OrdinalIgnoreCase));
                if (existingIndex >= 0)
                {
                    merged[existingIndex] = pack; // User folder overrides built-in by ID
                }
                else
                {
                    merged.Add(pack);
                }
            }
        }

        if (merged.Count == 0)
        {
            throw new InvalidOperationException("No valid character packs found in assets/characters.");
        }

        _characters = merged;
        _packWarnings = warnings;
        foreach (string warn in warnings)
        {
            _logger.Warn(warn);
        }

        if (!initialLoad)
        {
            _activeCharacter = ResolveActiveCharacter(_settings.ActiveCharacterId);
            if (!string.Equals(_settings.ActiveCharacterId, _activeCharacter.Manifest.Id, StringComparison.OrdinalIgnoreCase))
            {
                _settings.ActiveCharacterId = _activeCharacter.Manifest.Id;
                SaveSettings();
            }

            _fsm.SetCharacter(_activeCharacter.Manifest);
            RebuildFrameCache();
            PresentCurrentPose(force: true);
            StateOrSettingsChanged?.Invoke();
        }
    }

    public bool IsUserCharacterPack(CharacterPackDescriptor pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        string userRoot = Path.GetFullPath(_userCharsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string packRoot = Path.GetFullPath(pack.RootDirectory);
        return packRoot.StartsWith(userRoot, StringComparison.OrdinalIgnoreCase);
    }

    public ValidationResult SaveCustomCharacterPack(CustomCharacterPackRequest request, bool selectAfterSave = true)
    {
        ValidationResult result = CustomCharacterPackWriter.SavePack(_userCharsDir, request);
        if (!result.IsValid || result.Descriptor is null)
        {
            return result;
        }

        ReloadCharacterPacks();
        if (selectAfterSave)
        {
            SelectCharacter(result.Descriptor.Manifest.Id);
        }

        return result;
    }

    public bool DeleteCustomCharacterPack(string characterId)
    {
        bool deleted = CustomCharacterPackWriter.DeleteUserPack(_userCharsDir, characterId);
        if (!deleted)
        {
            return false;
        }

        ReloadCharacterPacks();
        return true;
    }

    public void ExportCharacterPackZip(CharacterPackDescriptor pack, string destinationZipPath) =>
        CustomCharacterPackWriter.ExportPackToZip(pack, destinationZipPath);

    public ValidationResult ImportCharacterPackZip(string zipFilePath, bool selectAfterImport = true)
    {
        ValidationResult result = CustomCharacterPackWriter.ImportPackFromZip(_userCharsDir, zipFilePath, overwriteExisting: false);
        if (!result.IsValid || result.Descriptor is null)
        {
            return result;
        }

        ReloadCharacterPacks();
        if (selectAfterImport)
        {
            SelectCharacter(result.Descriptor.Manifest.Id);
        }

        return result;
    }

    public void SelectCharacter(string characterId)
    {
        CharacterPackDescriptor? found = _characters.FirstOrDefault(c => string.Equals(c.Manifest.Id, characterId, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            return;
        }

        _activeCharacter = found;
        _settings.ActiveCharacterId = found.Manifest.Id;
        _fsm.SetCharacter(found.Manifest);
        RebuildFrameCache();
        PresentCurrentPose(force: true);
        SaveSettings();
        ShowDialogueBubble(DialogueCategory.Greet, isBreakReminder: false);
        StateOrSettingsChanged?.Invoke();
    }

    public void SetMovementMode(MovementMode mode)
    {
        _settings.MovementMode = mode;
        _settings.HasSavedPosition = true;
        _settings.SavedX = _fsm.BottomCenterX;
        _settings.SavedY = _fsm.BottomCenterY;
        _fsm.ApplySettings(_settings, _activeMonitor);
        SaveSettings();
        PresentCurrentPose(force: true);
        StateOrSettingsChanged?.Invoke();
    }

    public void SetClickThrough(bool enabled)
    {
        _settings.ClickThrough = enabled;
        _petWindow.SetClickThrough(enabled);
        SaveSettings();
        StateOrSettingsChanged?.Invoke();
    }

    public void SetCursorPlayEnabled(bool enabled)
    {
        _settings.EnableCursorPlay = enabled;
        SaveSettings();
        StateOrSettingsChanged?.Invoke();
    }

    public void SetAudioVibeEnabled(bool enabled)
    {
        _settings.EnableAudioVibe = enabled;
        SaveSettings();
        StateOrSettingsChanged?.Invoke();
    }

    public FocusTimerSnapshot GetFocusSnapshot() => _focusTimer.GetSnapshot();

    public void StartQuickReminder(int minutes, string? note = null)
    {
        _deferredFocusEvent = null;
        _focusTimer.StartQuickReminder(minutes, note);
        _lastQuickReminderLabel = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        _fsm.TriggerAttentionWave();

        string suffix = string.IsNullOrWhiteSpace(note) ? string.Empty : $": \"{note.Trim()}\"";
        string text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Localizer.Get(_settings.Language, "FocusBubbleQuickStarted"),
            Math.Clamp(minutes, 1, 240),
            suffix);
        ShowPromptBubble(text, BubblePromptKind.None, 4.2);
        PresentCurrentPose(force: true);
        StateOrSettingsChanged?.Invoke();
    }

    public void StartPomodoro(int focusMinutes = 25, int breakMinutes = 5)
    {
        _deferredFocusEvent = null;
        _focusTimer.StartPomodoro(focusMinutes, breakMinutes);
        _fsm.TriggerAttentionWave();

        string text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Localizer.Get(_settings.Language, "FocusBubblePomodoroStarted"),
            Math.Clamp(focusMinutes, 5, 90));
        ShowPromptBubble(text, BubblePromptKind.None, 4.2);
        PresentCurrentPose(force: true);
        StateOrSettingsChanged?.Invoke();
    }

    public void StartPomodoroBreak(int breakMinutes = 5)
    {
        _deferredFocusEvent = null;
        _focusTimer.StartPomodoroBreak(breakMinutes);
        StateOrSettingsChanged?.Invoke();
    }

    public void ToggleFocusTimerPause()
    {
        _focusTimer.TogglePause();
        StateOrSettingsChanged?.Invoke();
    }

    public void StopFocusTimer(bool clearBubble = true)
    {
        _focusTimer.Stop();
        _deferredFocusEvent = null;
        if (clearBubble && _bubblePromptKind is BubblePromptKind.QuickReminder or BubblePromptKind.PomodoroFocusDone or BubblePromptKind.PomodoroBreakDone)
        {
            _bubbleWindow.Hide();
            _bubbleRemainingSeconds = 0;
            _bubblePromptKind = BubblePromptKind.None;
        }

        StateOrSettingsChanged?.Invoke();
    }

    public void SetBreakReminderEnabled(bool enabled)
    {
        _settings.BreakReminderEnabled = enabled;
        _breakReminder.Configure(_settings.BreakReminderEnabled, _settings.BreakIntervalMinutes, _settings.ResetBreakOnSleep);
        if (!enabled && _bubblePromptKind == BubblePromptKind.BreakReminder)
        {
            _bubbleWindow.Hide();
            _bubbleRemainingSeconds = 0;
            _bubblePromptKind = BubblePromptKind.None;
        }

        SaveSettings();
        StateOrSettingsChanged?.Invoke();
    }

    public void UpdateSettings(Action<AppSettings> mutator, bool rebuildFrames = false)
    {
        mutator(_settings);
        _settings.Normalize();

        _breakReminder.Configure(_settings.BreakReminderEnabled, _settings.BreakIntervalMinutes, _settings.ResetBreakOnSleep);
        _petWindow.SetClickThrough(_settings.ClickThrough);
        _fsm.ApplySettings(_settings, _activeMonitor);
        WindowsStartupManager.SetEnabled(_settings.StartWithWindows);

        if (rebuildFrames)
        {
            RebuildFrameCache();
        }

        SaveSettings();
        PresentCurrentPose(force: true);
        StateOrSettingsChanged?.Invoke();
    }

    public void SummonToCenter()
    {
        MonitorDescriptor primary = _screenService.GetMonitors().First(m => m.IsPrimary);
        _activeMonitor = primary;
        _fsm.SummonToCenter(primary);
        RebuildFrameCache();
        PresentCurrentPose(force: true);
        ShowDialogueBubble(DialogueCategory.Greet, isBreakReminder: false);
    }

    public void TriggerBreakReminderNow()
    {
        _fsm.TriggerBreakReminder();
        PresentCurrentPose(force: true);
    }

    public void ResetBreakReminderTimer()
    {
        _breakReminder.AcknowledgeAndReset();
        if (_bubblePromptKind == BubblePromptKind.BreakReminder)
        {
            _bubbleWindow.Hide();
            _bubbleRemainingSeconds = 0;
            _bubblePromptKind = BubblePromptKind.None;
        }

        StateOrSettingsChanged?.Invoke();
    }

    public DiagnosticsSnapshot GetDiagnosticsSnapshot()
    {
        (double ramMb, uint gdi) = DwmThemeHelper.GetDiagnosticsSnapshot();
        PetPose pose = _fsm.CurrentPose;
        return new DiagnosticsSnapshot(
            ramMb,
            _cachedCpuPercent,
            gdi,
            pose.State,
            pose.ClipKey,
            pose.BottomCenterX,
            pose.BottomCenterY,
            _activeMonitor.DeviceName,
            _activeMonitor.DpiScale,
            _breakReminder.SecondsUntilNextReminder,
            _hiddenByFullscreen,
            _packWarnings);
    }

    private void WireEvents()
    {
        _fsm.InteractionTriggered += evt =>
        {
            if (evt.IsBreakReminder || _settings.EnableDialogues)
            {
                ShowDialogueBubble(evt.Category, evt.IsBreakReminder);
            }
        };

        _fsm.PositionCommitted += (x, y) =>
        {
            _settings.HasSavedPosition = true;
            _settings.SavedX = x;
            _settings.SavedY = y;
            SaveSettings();
        };

        _petWindow.Clicked += () =>
        {
            _fsm.HandleClick();
            PresentCurrentPose(force: true);
        };

        _petWindow.DoubleClicked += () =>
        {
            _fsm.HandleDoubleClick();
            PresentCurrentPose(force: true);
        };

        _petWindow.RightClicked += (x, y) => PetRightClicked?.Invoke(x, y);

        _petWindow.DragStarted += (x, y) =>
        {
            _dragLastCursorTime = _wallClock.Elapsed.TotalSeconds;
            _fsm.StartDrag(x, y);
            PresentCurrentPose(force: true);
        };

        _petWindow.DragMoved += (x, y) =>
        {
            double now = _wallClock.Elapsed.TotalSeconds;
            double dt = Math.Max(0.001, now - _dragLastCursorTime);
            _dragLastCursorTime = now;
            if (!_activeMonitor.Bounds.Contains(x, y))
            {
                _activeMonitor = _screenService.GetMonitorAt(x, y);
            }
            _fsm.UpdateDrag(x, y, dt);
            PresentCurrentPose(force: false);
        };

        _petWindow.DragEnded += () =>
        {
            double sinceMove = Math.Max(0.0, _wallClock.Elapsed.TotalSeconds - _dragLastCursorTime);
            _activeMonitor = _screenService.GetMonitorAt((int)Math.Round(_fsm.BottomCenterX), (int)Math.Round(_fsm.BottomCenterY));
            _windowInfos = _settings.PerchOnWindows ? _screenService.GetVisibleWindowPlatformInfos(_activeMonitor) : [];
            _fsm.EndDrag(_activeMonitor, null, sinceMove, _windowInfos);
            PresentCurrentPose(force: true);
        };

        _petWindow.HoverMoved += (x, _) => _fsm.NotifyMouseHoverMove(x);

        _petWindow.DpiChanged += _ =>
        {
            _activeMonitor = _screenService.GetMonitorAt((int)Math.Round(_fsm.BottomCenterX), (int)Math.Round(_fsm.BottomCenterY));
            RebuildFrameCache();
            _fsm.EnsureInsideMonitor(_activeMonitor);
            PresentCurrentPose(force: true);
        };

        _petWindow.DisplayEnvironmentChanged += RefreshMonitorBounds;
        _envMonitor.DisplayOrThemeChanged += () =>
        {
            RefreshMonitorBounds();
            if (_bubbleRemainingSeconds > 0)
            {
                // Keep bubble theme accurate if Windows Dark/Light changed.
                _bubbleRemainingSeconds = Math.Min(_bubbleRemainingSeconds, 0.2);
            }
        };

        _envMonitor.SystemResumed += sleepDuration =>
        {
            _lastStepWallSec = _wallClock.Elapsed.TotalSeconds;
            _breakReminder.OnSystemResume(sleepDuration);
            RefreshMonitorBounds();
            _logger.Info($"System resumed after ~{sleepDuration.TotalMinutes:F1} min.");
        };

        _bubbleWindow.BreakDoneClicked += () =>
        {
            BubblePromptKind kind = _bubblePromptKind;
            _bubbleRemainingSeconds = 0;
            _bubblePromptKind = BubblePromptKind.None;

            switch (kind)
            {
                case BubblePromptKind.BreakReminder:
                    _breakReminder.AcknowledgeAndReset();
                    break;
                case BubblePromptKind.PomodoroFocusDone:
                    StartPomodoroBreak(5);
                    break;
                case BubblePromptKind.PomodoroBreakDone:
                    StartPomodoro(25, 5);
                    break;
                case BubblePromptKind.QuickReminder:
                    break;
            }
        };

        _bubbleWindow.BreakSnoozeClicked += () =>
        {
            BubblePromptKind kind = _bubblePromptKind;
            _bubbleRemainingSeconds = 0;
            _bubblePromptKind = BubblePromptKind.None;

            switch (kind)
            {
                case BubblePromptKind.BreakReminder:
                    _breakReminder.Snooze(5);
                    break;
                case BubblePromptKind.QuickReminder:
                    StartQuickReminder(5, _lastQuickReminderLabel);
                    break;
                case BubblePromptKind.PomodoroFocusDone:
                    StartPomodoro(25, 5);
                    break;
                case BubblePromptKind.PomodoroBreakDone:
                    StopFocusTimer(clearBubble: true);
                    break;
            }
        };

        _bubbleWindow.Dismissed += () =>
        {
            _bubbleRemainingSeconds = 0;
            _bubblePromptKind = BubblePromptKind.None;
        };
    }

    private void RefreshMonitorBounds()
    {
        double prevDpi = _activeMonitor.DpiScale;
        _activeMonitor = _screenService.GetMonitorAt((int)Math.Round(_fsm.BottomCenterX), (int)Math.Round(_fsm.BottomCenterY));
        if (Math.Abs(prevDpi - _activeMonitor.DpiScale) > 0.01)
        {
            RebuildFrameCache();
        }

        _fsm.EnsureInsideMonitor(_activeMonitor);
        PresentCurrentPose(force: true);
    }

    private async Task RunAdaptiveLoopAsync(CancellationToken ct)
    {
        int currentPeriodMs = ComputeAdaptiveDelayMs();
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(currentPeriodMs));

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct))
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (_disposed)
            {
                break;
            }

            TickSimulation();

            int desiredPeriodMs = ComputeAdaptiveDelayMs();
            if (desiredPeriodMs != currentPeriodMs)
            {
                currentPeriodMs = desiredPeriodMs;
                timer.Period = TimeSpan.FromMilliseconds(currentPeriodMs);
            }
        }
    }

    private int ComputeAdaptiveDelayMs()
    {
        if (_hiddenByFullscreen)
        {
            _timerPrecision.SetActive(false);
            return 350;
        }

        PetState state = _fsm.State;
        if (state is PetState.Idle or PetState.Sit or PetState.Sleep &&
            _recentWindowRideBoostSec <= 0 &&
            !_fsm.IsAudioVibing)
        {
            _timerPrecision.SetActive(false);
            // Idle/Sit/Sleep wake at 2x clip cadence to save power while staying smooth.
            double targetHz = Math.Clamp(_fsm.TargetClipFps * 2.0, 8.0, 24.0);
            return (int)Math.Round(1000.0 / targetHz);
        }

        _timerPrecision.SetActive(true);
        return Math.Max(8, (int)Math.Round(1000.0 / _settings.MaxFps));
    }

    private void TickSimulation()
    {
        double now = _wallClock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastStepWallSec, 0.0, 0.1);
        _lastStepWallSec = now;

        _fullscreenCheckAccum += dt;
        if (_fullscreenCheckAccum >= 0.45)
        {
            _fullscreenCheckAccum = 0;
            UpdateFullscreenVisibility();
            if (!_hiddenByFullscreen)
            {
                _windowInfos = _settings.PerchOnWindows
                    ? _screenService.GetVisibleWindowPlatformInfos(_activeMonitor)
                    : [];
                _petWindow.EnsureTopmost();
                _bubbleWindow.EnsureTopmost();
            }
        }

        if (_breakReminder.Tick(dt))
        {
            if (!_hiddenByFullscreen)
            {
                _fsm.TriggerBreakReminder();
            }
            else
            {
                // Defer briefly while user is in fullscreen game/video.
                _breakReminder.Snooze(2);
            }
        }

        FocusTimerEvent? focusEvt = _focusTimer.Tick(dt);
        if (focusEvt is not null)
        {
            if (!_hiddenByFullscreen)
            {
                PresentFocusEvent(focusEvt);
            }
            else
            {
                _deferredFocusEvent = focusEvt;
            }
        }
        else if (!_hiddenByFullscreen && _deferredFocusEvent is not null)
        {
            FocusTimerEvent pending = _deferredFocusEvent;
            _deferredFocusEvent = null;
            PresentFocusEvent(pending);
        }

        if (!_hiddenByFullscreen)
        {
            WindowPlatformInfo? attachedWindowState = null;
            nint attachedHwnd = _fsm.AttachedWindowHandle;
            if (attachedHwnd != nint.Zero)
            {
                attachedWindowState = _settings.PerchOnWindows && _screenService.TryGetWindowBounds(attachedHwnd, out ScreenRect liveBounds)
                    ? new WindowPlatformInfo(attachedHwnd, liveBounds)
                    : new WindowPlatformInfo(nint.Zero, default);
            }

            CursorSnapshot? cursorSnapshot = null;
            if (_settings.EnableCursorPlay && WindowsScreenService.TryGetCursorPosition(out int cx, out int cy))
            {
                double speed = 0;
                if (_hasLastCursorPos && dt > 0.001)
                {
                    double dx = cx - _lastCursorX;
                    double dy = cy - _lastCursorY;
                    speed = Math.Sqrt((dx * dx) + (dy * dy)) / dt;
                }

                _lastCursorX = cx;
                _lastCursorY = cy;
                _hasLastCursorPos = true;
                cursorSnapshot = new CursorSnapshot(cx, cy, speed, IsValid: true);
            }
            else
            {
                _hasLastCursorPos = false;
            }

            double audioPeak = _settings.EnableAudioVibe ? _audioMeter.ReadPeakLevel() : 0.0;
            _fsm.Step(dt, _activeMonitor, null, _windowInfos, attachedWindowState, cursorSnapshot, audioPeak);
            if (_fsm.IsRidingMovingWindow)
            {
                _recentWindowRideBoostSec = 0.45;
            }
            else if (_recentWindowRideBoostSec > 0)
            {
                _recentWindowRideBoostSec = Math.Max(0, _recentWindowRideBoostSec - dt);
            }

            PresentCurrentPose(force: false);

            if (_bubbleRemainingSeconds > 0)
            {
                _bubbleRemainingSeconds -= dt;
                if (_bubbleRemainingSeconds <= 0)
                {
                    _bubbleRemainingSeconds = 0;
                    _bubblePromptKind = BubblePromptKind.None;
                    _bubbleWindow.Hide();
                }
            }
        }

        _fpsSampleAccum += dt;
        if (_fpsSampleAccum >= 1.0)
        {
            _measuredPresentFps = _framesPresentedThisSec;
            _framesPresentedThisSec = 0;
            _fpsSampleAccum = 0;

            double wallElapsed = now - _lastCpuSampleWallSec;
            if (wallElapsed >= 0.5)
            {
                using Process p = Process.GetCurrentProcess();
                TimeSpan cpuNow = p.TotalProcessorTime;
                double cpuDeltaSec = (cpuNow - _lastCpuTime).TotalSeconds;
                _cachedCpuPercent = Math.Clamp((cpuDeltaSec / (wallElapsed * Environment.ProcessorCount)) * 100.0, 0.0, 100.0);
                _lastCpuTime = cpuNow;
                _lastCpuSampleWallSec = now;
            }
        }
    }

    private void UpdateFullscreenVisibility()
    {
        bool shouldHide = _settings.HideOnFullscreen && _screenService.IsMonitorCoveredByFullscreenApp(_activeMonitor);
        if (shouldHide == _hiddenByFullscreen)
        {
            return;
        }

        _hiddenByFullscreen = shouldHide;
        _petWindow.SetVisible(!shouldHide);
        if (shouldHide)
        {
            _bubbleWindow.Hide();
        }
        else
        {
            _petWindow.EnsureTopmost();
            PresentCurrentPose(force: true);
        }
    }

    private void PresentCurrentPose(bool force)
    {
        if (_hiddenByFullscreen)
        {
            return;
        }

        PetPose pose = _fsm.CurrentPose;
        if (!_frameCache.TryGetFrame(pose.SheetPath, pose.FrameRow, pose.FrameColumn, out byte[] frameBytes))
        {
            return;
        }

        int frameW = _frameCache.ScaledWidth;
        int frameH = _frameCache.ScaledHeight;
        int left = (int)Math.Round(pose.BottomCenterX - (_activeCharacter.Manifest.Anchor.X * frameW));
        int top = (int)Math.Round(pose.BottomCenterY - (_activeCharacter.Manifest.Anchor.Y * frameH));
        bool flipX = !pose.FacingRight && _fsm.CurrentClipAllowsFlipX;
        int rotationBucket = Math.Abs(pose.RotationRadians) < 0.004
            ? 0
            : (int)Math.Round(pose.RotationRadians * 180.0 / Math.PI);
        string frameKey = $"{pose.SheetPath}:{pose.FrameRow}:{pose.FrameColumn}";

        bool samePixels = !force &&
            string.Equals(frameKey, _lastRenderedKey, StringComparison.Ordinal) &&
            flipX == _lastFlip &&
            rotationBucket == _lastRotationBucket &&
            Math.Abs(_settings.Opacity - _lastOpacity) < 0.005;

        bool moved = left != _lastRenderedX || top != _lastRenderedY;

        if (samePixels && !moved)
        {
            return;
        }

        if (samePixels && moved)
        {
            _petWindow.MovePosition(left, top);
        }
        else
        {
            bool smoothSampling = _activeCharacter.Manifest.RenderHint != RenderHint.Pixel;
            _petWindow.PresentFrame(
                frameBytes,
                frameW,
                frameH,
                left,
                top,
                flipX,
                _settings.Opacity,
                pose.RotationRadians,
                smoothSampling);
            _lastRenderedKey = frameKey;
            _lastFlip = flipX;
            _lastRotationBucket = rotationBucket;
            _lastOpacity = _settings.Opacity;
        }

        _lastRenderedX = left;
        _lastRenderedY = top;
        _framesPresentedThisSec++;

        if (moved && _bubbleRemainingSeconds > 0)
        {
            (int anchorX, int anchorTopY) = ComputeBubbleAnchor();
            _bubbleWindow.MoveAnchor(anchorX, anchorTopY, _activeMonitor);
        }
    }

    private (int AnchorX, int AnchorTopY) ComputeBubbleAnchor()
    {
        int anchorX = (int)Math.Round(_fsm.BottomCenterX);
        int anchorTopY = (int)Math.Round(_fsm.BottomCenterY - (_frameCache.ScaledHeight * _activeCharacter.Manifest.Anchor.Y) + (16 * _activeMonitor.DpiScale));
        return (anchorX, anchorTopY);
    }

    private void ShowGreetingBubble() => ShowDialogueBubble(DialogueCategory.Greet, isBreakReminder: false);

    private void ShowDialogueBubble(DialogueCategory category, bool isBreakReminder)
    {
        if (_hiddenByFullscreen)
        {
            return;
        }

        string text = _dialogueEngine.PickLine(_activeCharacter.Manifest, _settings.Language, category, _settings.BreakIntervalMinutes);
        string doneLabel = Localizer.Get(_settings.Language, "BubbleDone");
        string snoozeLabel = Localizer.Get(_settings.Language, "BubbleSnooze");
        ShowPromptBubble(
            text,
            isBreakReminder ? BubblePromptKind.BreakReminder : BubblePromptKind.None,
            isBreakReminder ? 45.0 : 4.8,
            doneLabel,
            snoozeLabel);
    }

    private void PresentFocusEvent(FocusTimerEvent evt)
    {
        AppLanguage lang = _settings.Language;
        _fsm.TriggerAttentionWave();

        switch (evt.Kind)
        {
            case FocusTimerEventKind.QuickReminderDue:
                _lastQuickReminderLabel = evt.Label;
                string suffix = string.IsNullOrWhiteSpace(evt.Label) ? string.Empty : $": \"{evt.Label}\"";
                string quickMsg = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Localizer.Get(lang, "FocusBubbleQuickDue"),
                    evt.DurationMinutes,
                    suffix);
                ShowPromptBubble(
                    quickMsg,
                    BubblePromptKind.QuickReminder,
                    60.0,
                    Localizer.Get(lang, "BubbleDone"),
                    Localizer.Get(lang, "BubbleSnooze"));
                break;

            case FocusTimerEventKind.PomodoroFocusCompleted:
                string workDoneMsg = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Localizer.Get(lang, "FocusBubblePomodoroWorkDone"),
                    evt.DurationMinutes,
                    evt.CompletedPomodoros,
                    5);
                ShowPromptBubble(
                    workDoneMsg,
                    BubblePromptKind.PomodoroFocusDone,
                    60.0,
                    Localizer.Get(lang, "FocusBtnStartBreak"),
                    Localizer.Get(lang, "FocusBtnNextWork"));
                break;

            case FocusTimerEventKind.PomodoroBreakCompleted:
                string breakDoneMsg = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Localizer.Get(lang, "FocusBubblePomodoroBreakDone"),
                    evt.DurationMinutes);
                ShowPromptBubble(
                    breakDoneMsg,
                    BubblePromptKind.PomodoroBreakDone,
                    60.0,
                    Localizer.Get(lang, "FocusBtnNextWork"),
                    Localizer.Get(lang, "FocusBtnStopPomodoro"));
                break;
        }

        StateOrSettingsChanged?.Invoke();
    }

    private void ShowPromptBubble(
        string text,
        BubblePromptKind promptKind,
        double durationSeconds,
        string doneLabel = "",
        string snoozeLabel = "")
    {
        if (_hiddenByFullscreen)
        {
            return;
        }

        bool hasButtons = promptKind != BubblePromptKind.None;
        (int anchorX, int anchorTopY) = ComputeBubbleAnchor();
        bool dark = DwmThemeHelper.IsWindowsDarkMode();
        _bubbleWindow.ShowMessage(
            text,
            anchorX,
            anchorTopY,
            _activeMonitor,
            dark,
            hasButtons,
            doneLabel,
            snoozeLabel,
            _settings.Opacity);

        _bubblePromptKind = promptKind;
        _bubbleRemainingSeconds = durationSeconds;
    }

    private enum BubblePromptKind
    {
        None = 0,
        BreakReminder = 1,
        QuickReminder = 2,
        PomodoroFocusDone = 3,
        PomodoroBreakDone = 4
    }

    private void RebuildFrameCache()
    {
        _frameCache.Rebuild(_activeCharacter, _settings.Scale, _activeMonitor.DpiScale);
        _lastRenderedKey = null;
    }

    private CharacterPackDescriptor ResolveActiveCharacter(string preferredId) =>
        _characters.FirstOrDefault(c => string.Equals(c.Manifest.Id, preferredId, StringComparison.OrdinalIgnoreCase))
        ?? _characters[0];

    private void SaveSettings()
    {
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            _logger.Error("Failed saving settings.", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
        _timerPrecision.Dispose();
        SaveSettings();
        _bubbleWindow.Dispose();
        _petWindow.Dispose();
        _frameCache.Dispose();
        _audioMeter.Dispose();
        _envMonitor.Dispose();
    }
}
