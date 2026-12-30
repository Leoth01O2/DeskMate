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
    IReadOnlyList<string> PackWarnings,
    int ActivePetCount = 1);

/// <summary>
/// Snapshot describing one active pet slot on the desktop.
/// </summary>
public sealed record SquadMemberSnapshot(int SlotIndex, string CharacterId, string CharacterName, bool IsPrimary);

/// <summary>
/// Coordinates multi-pet simulation, shared frame caching, CoreAudio peak monitoring, timers,
/// speech bubbles, and settings persistence under a single adaptive simulation loop.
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
    private readonly TypingActivityMonitor _typingMonitor = new();
    private readonly PetSquadCoordinator _squadCoordinator;
    private readonly HighPrecisionTimerController _timerPrecision = new();
    private readonly CancellationTokenSource _cts = new();

    private readonly Dictionary<FrameCachePoolKey, SpriteFrameCache> _frameCachePool = [];
    private readonly List<PetAgentInstance> _agents = [];
    private readonly List<PetStateMachine> _fsmScratch = [];
    private readonly Dictionary<string, IReadOnlyList<WindowPlatformInfo>> _windowInfosByMonitor = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _fullscreenByMonitor = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _builtInCharsDir;
    private readonly string _userCharsDir;

    private AppSettings _settings;
    private List<CharacterPackDescriptor> _characters = [];
    private List<string> _packWarnings = [];

    private FocusTimerEvent? _deferredFocusEvent;
    private PetAgentInstance? _cursorControlOwner;
    private (int X, int Y)? _lastInjectedCursorPos;
    private double _globalCursorControlCooldown;
    private bool _hasLastCursorPos;
    private int _lastCursorX;
    private int _lastCursorY;
    private double _fullscreenCheckAccum = 1.0; // Populate window bounds on very first tick.
    private double _systemBusyCheckAccum = 1.0;
    private bool _isSystemCursorBusy;
    private readonly Stopwatch _wallClock = Stopwatch.StartNew();
    private double _lastStepWallSec;
    private TimeSpan _lastCpuTime;
    private double _lastCpuSampleWallSec;
    private double _cachedCpuPercent;
    private double _fpsSampleAccum;
    private int _measuredPresentFps;
    private bool _disposed;

    public event Action? StateOrSettingsChanged;
    public event Action<int, int>? PetRightClicked;

    public AppSettings Settings => _settings;
    public IReadOnlyList<CharacterPackDescriptor> Characters => _characters;
    public CharacterPackDescriptor ActiveCharacter => _agents[0].Pack;
    public string UserCharactersDirectory => _userCharsDir;
    public string BuiltInCharactersDirectory => _builtInCharsDir;
    public string LogsDirectory => _logger.LogsDirectory;
    public int MeasuredPresentFps => _measuredPresentFps;

    /// <summary>Resolves the monitor descriptor enclosing the given physical screen coordinate.</summary>
    public MonitorDescriptor GetMonitorAt(int physicalX, int physicalY) =>
        _screenService.GetMonitorAt(physicalX, physicalY);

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
        _squadCoordinator = new PetSquadCoordinator(new SystemRandomSource());

        ReloadCharacterPacks(initialLoad: true);

        CharacterPackDescriptor primaryPack = ResolveActiveCharacter(_settings.ActiveCharacterId);
        _settings.ActiveCharacterId = primaryPack.Manifest.Id;

        MonitorDescriptor primaryMonitor = _settings.HasSavedPosition
            ? _screenService.GetMonitorAt((int)Math.Round(_settings.SavedX), (int)Math.Round(_settings.SavedY))
            : _screenService.GetMonitors().First(m => m.IsPrimary);

        _breakReminder.Configure(_settings.BreakReminderEnabled, _settings.BreakIntervalMinutes, _settings.ResetBreakOnSleep);

        PetAgentInstance primary = CreateAgentInstance(0, primaryPack, primaryMonitor, customSpawnX: null, spawnY: null);
        _agents.Add(primary);

        // Restore any saved extra companion slots safely.
        List<string> validExtras = [];
        for (int i = 0; i < _settings.SquadCharacterIds.Count && _agents.Count < AppSettings.MaxTotalPets; i++)
        {
            CharacterPackDescriptor? companionPack = FindCharacterExact(_settings.SquadCharacterIds[i]);
            if (companionPack is null)
            {
                continue;
            }

            validExtras.Add(companionPack.Manifest.Id);
            (double spawnX, double spawnY, bool facingRight) = ComputeCompanionSpawnPoint(_agents.Count, primary.Fsm.BottomCenterX, primaryMonitor);
            PetAgentInstance companion = CreateAgentInstance(_agents.Count, companionPack, primaryMonitor, spawnX, spawnY, facingRight);
            _agents.Add(companion);
        }

        _settings.SquadCharacterIds = validExtras;

        WireHostEnvironmentEvents();
        foreach (PetAgentInstance agent in _agents)
        {
            agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        }
    }

    public void Start()
    {
        _lastStepWallSec = _wallClock.Elapsed.TotalSeconds;
        using (Process p = Process.GetCurrentProcess())
        {
            _lastCpuTime = p.TotalProcessorTime;
        }
        _lastCpuSampleWallSec = _lastStepWallSec;

        ShowGreetingBubble(_agents[0]);
        _ = RunAdaptiveLoopAsync(_cts.Token);
    }

    public IReadOnlyList<SquadMemberSnapshot> GetSquadMembers() =>
        _agents.Select(a => new SquadMemberSnapshot(a.SlotIndex, a.Pack.Manifest.Id, a.Pack.Manifest.Name, a.IsPrimary)).ToList();

    public bool AddSquadPet(string characterId)
    {
        if (_disposed || _agents.Count >= AppSettings.MaxTotalPets)
        {
            return false;
        }

        CharacterPackDescriptor? pack = FindCharacterExact(characterId);
        if (pack is null)
        {
            return false;
        }

        PetAgentInstance primary = _agents[0];
        MonitorDescriptor monitor = primary.ActiveMonitor;
        (double spawnX, double spawnY, bool facingRight) = ComputeCompanionSpawnPoint(_agents.Count, primary.Fsm.BottomCenterX, monitor);

        PetAgentInstance companion = CreateAgentInstance(_agents.Count, pack, monitor, spawnX, spawnY, facingRight);
        _agents.Add(companion);

        _settings.SquadCharacterIds.Add(pack.Manifest.Id);
        _settings.Normalize();
        _squadCoordinator.Reset();

        companion.Fsm.TriggerAttentionWave();
        companion.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        if (_settings.EnableDialogues)
        {
            ShowDialogueBubble(companion, DialogueCategory.Greet, isBreakReminder: false);
        }

        SaveSettings();
        StateOrSettingsChanged?.Invoke();
        return true;
    }

    public bool RemoveSquadPet(int slotIndex)
    {
        if (_disposed || slotIndex <= 0 || slotIndex >= _agents.Count)
        {
            return false;
        }

        PetAgentInstance removed = _agents[slotIndex];
        _agents.RemoveAt(slotIndex);
        removed.Dispose();

        int extraIdx = slotIndex - 1;
        if (extraIdx >= 0 && extraIdx < _settings.SquadCharacterIds.Count)
        {
            _settings.SquadCharacterIds.RemoveAt(extraIdx);
        }

        RenumberSquadSlots();
        if (ReferenceEquals(_cursorControlOwner, removed))
        {
            _cursorControlOwner = null;
            _lastInjectedCursorPos = null;
        }
        PruneUnusedFrameCaches();
        _squadCoordinator.Reset();
        SaveSettings();
        StateOrSettingsChanged?.Invoke();
        return true;
    }

    public void ClearExtraSquadPets()
    {
        if (_disposed || _agents.Count <= 1)
        {
            return;
        }

        for (int i = _agents.Count - 1; i >= 1; i--)
        {
            if (ReferenceEquals(_cursorControlOwner, _agents[i]))
            {
                _cursorControlOwner = null;
                _lastInjectedCursorPos = null;
            }
            _agents[i].Dispose();
            _agents.RemoveAt(i);
        }

        _settings.SquadCharacterIds.Clear();
        PruneUnusedFrameCaches();
        _squadCoordinator.Reset();
        SaveSettings();
        StateOrSettingsChanged?.Invoke();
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

        if (!initialLoad && _agents.Count > 0)
        {
            // Remove any extra companion whose custom pack was deleted cleanly.
            for (int i = _agents.Count - 1; i >= 1; i--)
            {
                if (FindCharacterExact(_agents[i].Pack.Manifest.Id) is null)
                {
                    _agents[i].Dispose();
                    _agents.RemoveAt(i);
                }
            }

            CharacterPackDescriptor primaryPack = ResolveActiveCharacter(_settings.ActiveCharacterId);
            _settings.ActiveCharacterId = primaryPack.Manifest.Id;

            ClearFrameCachePool();

            List<string> syncedExtras = [];
            foreach (PetAgentInstance agent in _agents)
            {
                CharacterPackDescriptor resolved = agent.IsPrimary
                    ? primaryPack
                    : (FindCharacterExact(agent.Pack.Manifest.Id) ?? primaryPack);
                agent.Pack = resolved;
                agent.Fsm.SetCharacter(resolved.Manifest);
                agent.FrameCache = GetOrCreateFrameCache(resolved, agent.ActiveMonitor);
                agent.InvalidateRenderState();
                agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
                if (!agent.IsPrimary)
                {
                    syncedExtras.Add(resolved.Manifest.Id);
                }
            }

            _settings.SquadCharacterIds = syncedExtras;
            RenumberSquadSlots();
            _squadCoordinator.Reset();
            SaveSettings();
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
        CharacterPackDescriptor? found = FindCharacterExact(characterId);
        if (found is null)
        {
            return;
        }

        PetAgentInstance primary = _agents[0];
        primary.Pack = found;
        _settings.ActiveCharacterId = found.Manifest.Id;
        primary.Fsm.SetCharacter(found.Manifest);
        primary.FrameCache = GetOrCreateFrameCache(found, primary.ActiveMonitor);
        primary.InvalidateRenderState();
        PruneUnusedFrameCaches();

        primary.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        SaveSettings();
        ShowDialogueBubble(primary, DialogueCategory.Greet, isBreakReminder: false);
        StateOrSettingsChanged?.Invoke();
    }

    public void SetMovementMode(MovementMode mode)
    {
        PetAgentInstance primary = _agents[0];
        _settings.MovementMode = mode;
        _settings.HasSavedPosition = true;
        _settings.SavedX = primary.Fsm.BottomCenterX;
        _settings.SavedY = primary.Fsm.BottomCenterY;

        foreach (PetAgentInstance agent in _agents)
        {
            agent.Fsm.ApplySettings(_settings, agent.ActiveMonitor);
            agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        }

        SaveSettings();
        StateOrSettingsChanged?.Invoke();
    }

    public void SetClickThrough(bool enabled)
    {
        _settings.ClickThrough = enabled;
        foreach (PetAgentInstance agent in _agents)
        {
            agent.SpriteWindow.SetClickThrough(enabled);
        }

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

    public void SetCursorControlEnabled(bool enabled)
    {
        _settings.EnableCursorControl = enabled;
        if (!enabled)
        {
            _cursorControlOwner = null;
            _lastInjectedCursorPos = null;
        }

        foreach (PetAgentInstance agent in _agents)
        {
            agent.Fsm.ApplySettings(_settings, agent.ActiveMonitor);
        }

        SaveSettings();
        StateOrSettingsChanged?.Invoke();
    }

    public FocusTimerSnapshot GetFocusSnapshot() => _focusTimer.GetSnapshot();

    public void StartQuickReminder(int minutes, string? note = null)
    {
        PetAgentInstance primary = _agents[0];
        _deferredFocusEvent = null;
        _focusTimer.StartQuickReminder(minutes, note);
        primary.LastQuickReminderLabel = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        primary.Fsm.TriggerAttentionWave();

        string suffix = string.IsNullOrWhiteSpace(note) ? string.Empty : $": \"{note.Trim()}\"";
        string text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Localizer.Get(_settings.Language, "FocusBubbleQuickStarted"),
            Math.Clamp(minutes, 1, 240),
            suffix);
        ShowAgentPromptBubble(primary, text, BubblePromptKind.None, 4.2);
        primary.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        StateOrSettingsChanged?.Invoke();
    }

    public void StartPomodoro(int focusMinutes = 25, int breakMinutes = 5)
    {
        PetAgentInstance primary = _agents[0];
        _deferredFocusEvent = null;
        _focusTimer.StartPomodoro(focusMinutes, breakMinutes);
        primary.Fsm.TriggerAttentionWave();

        string text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Localizer.Get(_settings.Language, "FocusBubblePomodoroStarted"),
            Math.Clamp(focusMinutes, 5, 90));
        ShowAgentPromptBubble(primary, text, BubblePromptKind.None, 4.2);
        primary.PresentCurrentPose(force: true, opacity: _settings.Opacity);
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
        PetAgentInstance primary = _agents[0];
        _focusTimer.Stop();
        _deferredFocusEvent = null;
        if (clearBubble && primary.ActiveBubblePrompt is BubblePromptKind.QuickReminder or BubblePromptKind.PomodoroFocusDone or BubblePromptKind.PomodoroBreakDone)
        {
            primary.HideBubble();
        }

        StateOrSettingsChanged?.Invoke();
    }

    public void SetBreakReminderEnabled(bool enabled)
    {
        _settings.BreakReminderEnabled = enabled;
        _breakReminder.Configure(_settings.BreakReminderEnabled, _settings.BreakIntervalMinutes, _settings.ResetBreakOnSleep);
        if (!enabled && _agents[0].ActiveBubblePrompt == BubblePromptKind.BreakReminder)
        {
            _agents[0].HideBubble();
        }

        SaveSettings();
        StateOrSettingsChanged?.Invoke();
    }

    public void UpdateSettings(Action<AppSettings> mutator, bool rebuildFrames = false)
    {
        mutator(_settings);
        _settings.Normalize();

        _breakReminder.Configure(_settings.BreakReminderEnabled, _settings.BreakIntervalMinutes, _settings.ResetBreakOnSleep);
        WindowsStartupManager.SetEnabled(_settings.StartWithWindows);

        if (rebuildFrames)
        {
            ClearFrameCachePool();
        }

        foreach (PetAgentInstance agent in _agents)
        {
            agent.SpriteWindow.SetClickThrough(_settings.ClickThrough);
            agent.Fsm.ApplySettings(_settings, agent.ActiveMonitor);
            if (rebuildFrames)
            {
                agent.FrameCache = GetOrCreateFrameCache(agent.Pack, agent.ActiveMonitor);
                agent.InvalidateRenderState();
            }

            agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        }

        SaveSettings();
        StateOrSettingsChanged?.Invoke();
    }

    public void SummonToCenter()
    {
        MonitorDescriptor primaryMon = _screenService.GetMonitors().First(m => m.IsPrimary);
        ClearFrameCachePool();

        for (int i = 0; i < _agents.Count; i++)
        {
            PetAgentInstance agent = _agents[i];
            agent.ActiveMonitor = primaryMon;
            agent.FrameCache = GetOrCreateFrameCache(agent.Pack, primaryMon);
            agent.InvalidateRenderState();

            if (agent.IsPrimary)
            {
                agent.Fsm.SummonToCenter(primaryMon);
            }
            else
            {
                (double spawnX, double spawnY, bool facingRight) = ComputeCompanionSpawnPoint(
                    i,
                    primaryMon.WorkArea.Left + (primaryMon.WorkArea.Width * 0.5),
                    primaryMon);
                agent.Fsm.PlaceAt(spawnX, spawnY, facingRight, primaryMon);
            }

            agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        }

        ShowDialogueBubble(_agents[0], DialogueCategory.Greet, isBreakReminder: false);
    }

    public void TriggerBreakReminderNow()
    {
        PetAgentInstance primary = _agents[0];
        primary.Fsm.TriggerBreakReminder();
        primary.PresentCurrentPose(force: true, opacity: _settings.Opacity);
    }

    public void ResetBreakReminderTimer()
    {
        _breakReminder.AcknowledgeAndReset();
        if (_agents[0].ActiveBubblePrompt == BubblePromptKind.BreakReminder)
        {
            _agents[0].HideBubble();
        }

        StateOrSettingsChanged?.Invoke();
    }

    public DiagnosticsSnapshot GetDiagnosticsSnapshot()
    {
        (double ramMb, uint gdi) = DwmThemeHelper.GetDiagnosticsSnapshot();
        PetAgentInstance primary = _agents[0];
        PetPose pose = primary.Fsm.CurrentPose;
        return new DiagnosticsSnapshot(
            ramMb,
            _cachedCpuPercent,
            gdi,
            pose.State,
            pose.ClipKey,
            pose.BottomCenterX,
            pose.BottomCenterY,
            primary.ActiveMonitor.DeviceName,
            primary.ActiveMonitor.DpiScale,
            _breakReminder.SecondsUntilNextReminder,
            primary.HiddenByFullscreen,
            _packWarnings,
            _agents.Count);
    }

    private PetAgentInstance CreateAgentInstance(
        int slotIndex,
        CharacterPackDescriptor pack,
        MonitorDescriptor initialMonitor,
        double? customSpawnX,
        double? spawnY,
        bool facingRight = true)
    {
        PetStateMachine fsm = new(pack.Manifest, _settings, initialMonitor, new SystemRandomSource());
        if (customSpawnX.HasValue && spawnY.HasValue)
        {
            fsm.PlaceAt(customSpawnX.Value, spawnY.Value, facingRight, initialMonitor);
        }

        SpriteFrameCache cache = GetOrCreateFrameCache(pack, initialMonitor);
        PetAgentInstance agent = new(slotIndex, pack, fsm, initialMonitor, cache, _settings.ClickThrough);
        WireAgentEvents(agent);
        return agent;
    }

    private void WireAgentEvents(PetAgentInstance agent)
    {
        agent.Fsm.InteractionTriggered += evt =>
        {
            if (evt.IsBreakReminder || _settings.EnableDialogues)
            {
                ShowDialogueBubble(agent, evt.Category, evt.IsBreakReminder && agent.IsPrimary);
            }
        };

        agent.Fsm.PositionCommitted += (x, y) =>
        {
            if (agent.IsPrimary)
            {
                _settings.HasSavedPosition = true;
                _settings.SavedX = x;
                _settings.SavedY = y;
                SaveSettings();
            }
        };

        agent.SpriteWindow.Clicked += () =>
        {
            agent.Fsm.HandleClick();
            agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        };

        agent.SpriteWindow.DoubleClicked += () =>
        {
            agent.Fsm.HandleDoubleClick();
            agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        };

        agent.SpriteWindow.RightClicked += (x, y) => PetRightClicked?.Invoke(x, y);

        agent.SpriteWindow.DragStarted += (x, y) =>
        {
            agent.DragLastCursorTime = _wallClock.Elapsed.TotalSeconds;
            agent.Fsm.StartDrag(x, y);
            agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        };

        agent.SpriteWindow.DragMoved += (x, y) =>
        {
            double now = _wallClock.Elapsed.TotalSeconds;
            double dt = Math.Max(0.001, now - agent.DragLastCursorTime);
            agent.DragLastCursorTime = now;
            if (!agent.ActiveMonitor.Bounds.Contains(x, y))
            {
                MonitorDescriptor nextMon = _screenService.GetMonitorAt(x, y);
                bool dpiChanged = Math.Abs(nextMon.DpiScale - agent.ActiveMonitor.DpiScale) > 0.01;
                agent.ActiveMonitor = nextMon;
                if (dpiChanged)
                {
                    agent.FrameCache = GetOrCreateFrameCache(agent.Pack, nextMon);
                    agent.InvalidateRenderState();
                }
            }
            agent.Fsm.UpdateDrag(x, y, dt);
            agent.PresentCurrentPose(force: false, opacity: _settings.Opacity);
        };

        agent.SpriteWindow.DragEnded += () =>
        {
            double sinceMove = Math.Max(0.0, _wallClock.Elapsed.TotalSeconds - agent.DragLastCursorTime);
            MonitorDescriptor dropMon = _screenService.GetMonitorAt(
                (int)Math.Round(agent.Fsm.BottomCenterX),
                (int)Math.Round(agent.Fsm.BottomCenterY));
            if (Math.Abs(dropMon.DpiScale - agent.ActiveMonitor.DpiScale) > 0.01)
            {
                agent.FrameCache = GetOrCreateFrameCache(agent.Pack, dropMon);
                agent.InvalidateRenderState();
            }
            agent.ActiveMonitor = dropMon;

            IReadOnlyList<WindowPlatformInfo> winInfos = _settings.PerchOnWindows
                ? _screenService.GetVisibleWindowPlatformInfos(dropMon)
                : [];
            _windowInfosByMonitor[dropMon.DeviceName] = winInfos;

            agent.Fsm.EndDrag(dropMon, null, sinceMove, winInfos);
            agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
        };

        agent.SpriteWindow.HoverMoved += (x, _) => agent.Fsm.NotifyMouseHoverMove(x);

        agent.SpriteWindow.DpiChanged += _ => RefreshAgentMonitor(agent);
        agent.SpriteWindow.DisplayEnvironmentChanged += RefreshMonitorBounds;

        agent.BubbleWindow.BreakDoneClicked += () =>
        {
            BubblePromptKind kind = agent.ActiveBubblePrompt;
            agent.BubbleRemainingSeconds = 0;
            agent.ActiveBubblePrompt = BubblePromptKind.None;
            if (!agent.IsPrimary)
            {
                return;
            }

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

        agent.BubbleWindow.BreakSnoozeClicked += () =>
        {
            BubblePromptKind kind = agent.ActiveBubblePrompt;
            agent.BubbleRemainingSeconds = 0;
            agent.ActiveBubblePrompt = BubblePromptKind.None;
            if (!agent.IsPrimary)
            {
                return;
            }

            switch (kind)
            {
                case BubblePromptKind.BreakReminder:
                    _breakReminder.Snooze(5);
                    break;
                case BubblePromptKind.QuickReminder:
                    StartQuickReminder(5, agent.LastQuickReminderLabel);
                    break;
                case BubblePromptKind.PomodoroFocusDone:
                    StartPomodoro(25, 5);
                    break;
                case BubblePromptKind.PomodoroBreakDone:
                    StopFocusTimer(clearBubble: true);
                    break;
            }
        };

        agent.BubbleWindow.Dismissed += () =>
        {
            agent.BubbleRemainingSeconds = 0;
            agent.ActiveBubblePrompt = BubblePromptKind.None;
        };
    }

    private void WireHostEnvironmentEvents()
    {
        _envMonitor.DisplayOrThemeChanged += () =>
        {
            RefreshMonitorBounds();
            foreach (PetAgentInstance agent in _agents)
            {
                if (agent.BubbleRemainingSeconds > 0)
                {
                    agent.BubbleRemainingSeconds = Math.Min(agent.BubbleRemainingSeconds, 0.2);
                }
            }
        };

        _envMonitor.SystemResumed += sleepDuration =>
        {
            _lastStepWallSec = _wallClock.Elapsed.TotalSeconds;
            _breakReminder.OnSystemResume(sleepDuration);
            RefreshMonitorBounds();
            _logger.Info($"System resumed after ~{sleepDuration.TotalMinutes:F1} min.");
        };
    }

    private void RefreshAgentMonitor(PetAgentInstance agent)
    {
        double prevDpi = agent.ActiveMonitor.DpiScale;
        agent.ActiveMonitor = _screenService.GetMonitorAt((int)Math.Round(agent.Fsm.BottomCenterX), (int)Math.Round(agent.Fsm.BottomCenterY));
        if (Math.Abs(prevDpi - agent.ActiveMonitor.DpiScale) > 0.01)
        {
            agent.FrameCache = GetOrCreateFrameCache(agent.Pack, agent.ActiveMonitor);
            agent.InvalidateRenderState();
        }

        agent.Fsm.EnsureInsideMonitor(agent.ActiveMonitor);
        agent.PresentCurrentPose(force: true, opacity: _settings.Opacity);
    }

    private void RefreshMonitorBounds()
    {
        foreach (PetAgentInstance agent in _agents)
        {
            RefreshAgentMonitor(agent);
        }

        PruneUnusedFrameCaches();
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
        bool anyVisible = false;
        bool anyBusy = false;
        double minIdleFps = 24.0;

        foreach (PetAgentInstance agent in _agents)
        {
            if (agent.HiddenByFullscreen)
            {
                continue;
            }

            anyVisible = true;
            if (agent.IsBusyOrMoving)
            {
                anyBusy = true;
                break;
            }

            minIdleFps = Math.Min(minIdleFps, agent.Fsm.TargetClipFps);
        }

        if (!anyVisible)
        {
            _timerPrecision.SetActive(false);
            return 350;
        }

        if (!anyBusy)
        {
            _timerPrecision.SetActive(false);
            double targetHz = Math.Clamp(minIdleFps * 2.0, 8.0, 24.0);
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
            PollMonitorsAndVisibility();
        }

        _systemBusyCheckAccum += dt;
        if (_systemBusyCheckAccum >= 0.25)
        {
            _systemBusyCheckAccum = 0;
            _isSystemCursorBusy = WindowsScreenService.IsSystemCursorBusy();
        }

        PetAgentInstance primary = _agents[0];
        if (_breakReminder.Tick(dt))
        {
            if (!primary.HiddenByFullscreen)
            {
                primary.Fsm.TriggerBreakReminder();
            }
            else
            {
                _breakReminder.Snooze(2);
            }
        }

        FocusTimerEvent? focusEvt = _focusTimer.Tick(dt);
        if (focusEvt is not null)
        {
            if (!primary.HiddenByFullscreen)
            {
                PresentFocusEvent(focusEvt);
            }
            else
            {
                _deferredFocusEvent = focusEvt;
            }
        }
        else if (!primary.HiddenByFullscreen && _deferredFocusEvent is not null)
        {
            FocusTimerEvent pending = _deferredFocusEvent;
            _deferredFocusEvent = null;
            PresentFocusEvent(pending);
        }

        if (_globalCursorControlCooldown > 0)
        {
            _globalCursorControlCooldown = Math.Max(0, _globalCursorControlCooldown - dt);
        }

        CursorSnapshot? cursorSnapshot = SampleSharedCursor(dt);
        _typingMonitor.Sample(dt, suppressDetection: _cursorControlOwner is not null && _lastInjectedCursorPos is not null);
        bool userTyping = _typingMonitor.IsUserTyping;
        double audioPeak = _settings.EnableAudioVibe ? _audioMeter.ReadPeakLevel() : 0.0;

        _fsmScratch.Clear();
        foreach (PetAgentInstance agent in _agents)
        {
            if (agent.HiddenByFullscreen)
            {
                if (ReferenceEquals(_cursorControlOwner, agent))
                {
                    _cursorControlOwner = null;
                    _lastInjectedCursorPos = null;
                }
                continue;
            }

            IReadOnlyList<WindowPlatformInfo> winInfos = _settings.PerchOnWindows &&
                _windowInfosByMonitor.TryGetValue(agent.ActiveMonitor.DeviceName, out IReadOnlyList<WindowPlatformInfo>? cachedWins)
                ? cachedWins
                : [];

            WindowPlatformInfo? attachedWindowState = null;
            nint attachedHwnd = agent.Fsm.AttachedWindowHandle;
            if (attachedHwnd != nint.Zero)
            {
                attachedWindowState = _settings.PerchOnWindows && _screenService.TryGetWindowBounds(attachedHwnd, out ScreenRect liveBounds)
                    ? new WindowPlatformInfo(attachedHwnd, liveBounds)
                    : new WindowPlatformInfo(nint.Zero, default);
            }

            bool allowCursorControl = _settings.EnableCursorControl &&
                !_settings.ClickThrough &&
                !userTyping &&
                (ReferenceEquals(_cursorControlOwner, agent) || (_cursorControlOwner is null && _globalCursorControlCooldown <= 0));

            agent.Fsm.Step(dt, agent.ActiveMonitor, null, winInfos, attachedWindowState, cursorSnapshot, audioPeak, allowCursorControl, _isSystemCursorBusy);

            if (_cursorControlOwner is null && agent.Fsm.IsControllingCursor)
            {
                _cursorControlOwner = agent;
            }

            if (agent.Fsm.IsRidingMovingWindow)
            {
                agent.RecentWindowRideBoostSec = 0.45;
            }
            else if (agent.RecentWindowRideBoostSec > 0)
            {
                agent.RecentWindowRideBoostSec = Math.Max(0, agent.RecentWindowRideBoostSec - dt);
            }

            _fsmScratch.Add(agent.Fsm);
        }

        if (_fsmScratch.Count > 1)
        {
            _squadCoordinator.Update(dt, _fsmScratch, primary.ActiveMonitor, _settings);
        }

        ApplyActiveCursorControl();

        foreach (PetAgentInstance agent in _agents)
        {
            if (!agent.HiddenByFullscreen)
            {
                agent.PresentCurrentPose(force: false, opacity: _settings.Opacity);
                agent.TickBubble(dt);
            }
        }

        UpdatePerformanceCounters(now, dt);
    }

    private void PollMonitorsAndVisibility()
    {
        _fullscreenByMonitor.Clear();
        _windowInfosByMonitor.Clear();

        foreach (PetAgentInstance agent in _agents)
        {
            MonitorDescriptor mon = agent.ActiveMonitor;
            if (!_fullscreenByMonitor.TryGetValue(mon.DeviceName, out bool covered))
            {
                covered = _settings.HideOnFullscreen && _screenService.IsMonitorCoveredByFullscreenApp(mon);
                _fullscreenByMonitor[mon.DeviceName] = covered;
            }

            agent.SetFullscreenHidden(covered);

            if (!covered)
            {
                if (_settings.PerchOnWindows && !_windowInfosByMonitor.ContainsKey(mon.DeviceName))
                {
                    _windowInfosByMonitor[mon.DeviceName] = _screenService.GetVisibleWindowPlatformInfos(mon);
                }

                agent.SpriteWindow.EnsureTopmost();
                agent.BubbleWindow.EnsureTopmost();
            }
        }
    }

    private CursorSnapshot? SampleSharedCursor(double dt)
    {
        if ((_settings.EnableCursorPlay || _settings.EnableCursorControl) && WindowsScreenService.TryGetCursorPosition(out int cx, out int cy))
        {
            bool anyButtonDown = WindowsScreenService.IsAnyMouseButtonDown();
            double userExternalDelta = 0.0;
            if (_cursorControlOwner is not null && _lastInjectedCursorPos is (int lx, int ly))
            {
                double edx = cx - lx;
                double edy = cy - ly;
                userExternalDelta = Math.Sqrt((edx * edx) + (edy * edy));
            }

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
            return new CursorSnapshot(cx, cy, speed, IsValid: true, AnyButtonDown: anyButtonDown, UserExternalDeltaPx: userExternalDelta);
        }

        _hasLastCursorPos = false;
        return null;
    }

    private void ApplyActiveCursorControl()
    {
        if (_cursorControlOwner is null)
        {
            return;
        }

        PetAgentInstance owner = _cursorControlOwner;
        if (!owner.Fsm.IsControllingCursor ||
            !_settings.EnableCursorControl ||
            _settings.ClickThrough ||
            _typingMonitor.IsUserTyping ||
            owner.HiddenByFullscreen ||
            WindowsScreenService.IsAnyMouseButtonDown())
        {
            if (owner.Fsm.IsControllingCursor)
            {
                owner.Fsm.AbortCursorControl(6.0);
            }

            _cursorControlOwner = null;
            _lastInjectedCursorPos = null;
            _globalCursorControlCooldown = 6.5;
            return;
        }

        if (owner.Fsm.DesiredCursorPosition is (double tx, double ty))
        {
            int ix = (int)Math.Round(tx);
            int iy = (int)Math.Round(ty);
            if (WindowsScreenService.TrySetCursorPosition(ix, iy))
            {
                _lastInjectedCursorPos = (ix, iy);
                _lastCursorX = ix;
                _lastCursorY = iy;
                _hasLastCursorPos = true;
            }
            else
            {
                owner.Fsm.AbortCursorControl(10.0);
                _cursorControlOwner = null;
                _lastInjectedCursorPos = null;
                _globalCursorControlCooldown = 10.0;
            }
        }
    }

    private void UpdatePerformanceCounters(double now, double dt)
    {
        _fpsSampleAccum += dt;
        if (_fpsSampleAccum < 1.0)
        {
            return;
        }

        int totalFrames = 0;
        foreach (PetAgentInstance agent in _agents)
        {
            totalFrames += agent.FramesPresentedSinceLastSample;
            agent.FramesPresentedSinceLastSample = 0;
        }

        _measuredPresentFps = _agents.Count > 0 ? totalFrames / _agents.Count : 0;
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

    private void ShowGreetingBubble(PetAgentInstance agent) =>
        ShowDialogueBubble(agent, DialogueCategory.Greet, isBreakReminder: false);

    private void ShowDialogueBubble(PetAgentInstance agent, DialogueCategory category, bool isBreakReminder)
    {
        if (agent.HiddenByFullscreen)
        {
            return;
        }

        string text = _dialogueEngine.PickLine(agent.Pack.Manifest, _settings.Language, category, _settings.BreakIntervalMinutes);
        string doneLabel = Localizer.Get(_settings.Language, "BubbleDone");
        string snoozeLabel = Localizer.Get(_settings.Language, "BubbleSnooze");
        ShowAgentPromptBubble(
            agent,
            text,
            isBreakReminder ? BubblePromptKind.BreakReminder : BubblePromptKind.None,
            isBreakReminder ? 45.0 : 4.8,
            doneLabel,
            snoozeLabel);
    }

    private void PresentFocusEvent(FocusTimerEvent evt)
    {
        PetAgentInstance primary = _agents[0];
        AppLanguage lang = _settings.Language;
        primary.Fsm.TriggerAttentionWave();

        switch (evt.Kind)
        {
            case FocusTimerEventKind.QuickReminderDue:
                primary.LastQuickReminderLabel = evt.Label;
                string suffix = string.IsNullOrWhiteSpace(evt.Label) ? string.Empty : $": \"{evt.Label}\"";
                string quickMsg = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Localizer.Get(lang, "FocusBubbleQuickDue"),
                    evt.DurationMinutes,
                    suffix);
                ShowAgentPromptBubble(
                    primary,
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
                ShowAgentPromptBubble(
                    primary,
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
                ShowAgentPromptBubble(
                    primary,
                    breakDoneMsg,
                    BubblePromptKind.PomodoroBreakDone,
                    60.0,
                    Localizer.Get(lang, "FocusBtnNextWork"),
                    Localizer.Get(lang, "FocusBtnStopPomodoro"));
                break;
        }

        StateOrSettingsChanged?.Invoke();
    }

    private void ShowAgentPromptBubble(
        PetAgentInstance agent,
        string text,
        BubblePromptKind promptKind,
        double durationSeconds,
        string doneLabel = "",
        string snoozeLabel = "")
    {
        bool dark = DwmThemeHelper.IsWindowsDarkMode();
        agent.ShowPromptBubble(text, promptKind, durationSeconds, dark, _settings.Opacity, doneLabel, snoozeLabel);
    }

    private SpriteFrameCache GetOrCreateFrameCache(CharacterPackDescriptor pack, MonitorDescriptor monitor)
    {
        FrameCachePoolKey key = new(pack.Manifest.Id, Math.Round(_settings.Scale, 3), Math.Round(monitor.DpiScale, 3));
        if (_frameCachePool.TryGetValue(key, out SpriteFrameCache? existing))
        {
            return existing;
        }

        SpriteFrameCache created = new();
        created.Rebuild(pack, _settings.Scale, monitor.DpiScale);
        _logger.Info(
            $"FrameCache '{pack.Manifest.Id}' @ scale={_settings.Scale:0.00} dpi={monitor.DpiScale:0.00}: " +
            $"{created.EstimatedMemoryBytes / 1024.0 / 1024.0:0.00} MB trimmed vs " +
            $"{created.UncompressedFullFrameBytes / 1024.0 / 1024.0:0.00} MB full (-{created.MemorySavedPercent:0.0}%).");
        _frameCachePool[key] = created;
        return created;
    }

    private void PruneUnusedFrameCaches()
    {
        HashSet<SpriteFrameCache> inUse = [];
        foreach (PetAgentInstance agent in _agents)
        {
            inUse.Add(agent.FrameCache);
        }

        List<FrameCachePoolKey> toRemove = [];
        foreach ((FrameCachePoolKey key, SpriteFrameCache cache) in _frameCachePool)
        {
            if (!inUse.Contains(cache))
            {
                toRemove.Add(key);
            }
        }

        foreach (FrameCachePoolKey key in toRemove)
        {
            _frameCachePool[key].Dispose();
            _frameCachePool.Remove(key);
        }
    }

    private void ClearFrameCachePool()
    {
        foreach (SpriteFrameCache cache in _frameCachePool.Values)
        {
            cache.Dispose();
        }
        _frameCachePool.Clear();
    }

    private void RenumberSquadSlots()
    {
        for (int i = 0; i < _agents.Count; i++)
        {
            _agents[i].SlotIndex = i;
        }
    }

    private static (double X, double Y, bool FacingRight) ComputeCompanionSpawnPoint(int slotIndex, double anchorX, MonitorDescriptor monitor)
    {
        double dpi = Math.Max(0.5, monitor.DpiScale);
        double offsetDip = slotIndex switch
        {
            1 => -135.0,
            2 => 135.0,
            _ => -245.0
        };
        double x = Math.Clamp(anchorX + (offsetDip * dpi), monitor.WorkArea.Left + (48 * dpi), monitor.WorkArea.Right - (48 * dpi));
        return (x, monitor.WorkArea.Bottom, offsetDip < 0);
    }

    private CharacterPackDescriptor? FindCharacterExact(string? characterId) =>
        string.IsNullOrWhiteSpace(characterId)
            ? null
            : _characters.FirstOrDefault(c => string.Equals(c.Manifest.Id, characterId, StringComparison.OrdinalIgnoreCase));

    private CharacterPackDescriptor ResolveActiveCharacter(string preferredId) =>
        FindCharacterExact(preferredId) ?? _characters[0];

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

        foreach (PetAgentInstance agent in _agents)
        {
            agent.Dispose();
        }
        _agents.Clear();

        ClearFrameCachePool();
        _typingMonitor.Dispose();
        _audioMeter.Dispose();
        _envMonitor.Dispose();
    }

    private readonly record struct FrameCachePoolKey(string CharacterId, double RoundedScale, double RoundedDpi)
    {
        public bool Equals(FrameCachePoolKey other) =>
            RoundedScale.Equals(other.RoundedScale) &&
            RoundedDpi.Equals(other.RoundedDpi) &&
            string.Equals(CharacterId, other.CharacterId, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(CharacterId), RoundedScale, RoundedDpi);
    }
}
