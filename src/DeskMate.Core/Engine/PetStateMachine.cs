using DeskMate.Core.Models;
using DeskMate.Core.Services;

namespace DeskMate.Core.Engine;

/// <summary>
/// Event raised when the pet wants to show a visual dialogue bubble or reaction.
/// </summary>
public sealed record PetInteractionEvent(DialogueCategory Category, bool IsBreakReminder = false);

/// <summary>
/// Deterministic finite state machine and 2D physics simulation for the desktop pet.
/// Operates in physical screen pixels so mixed-DPI dragging remains pixel-accurate.
/// </summary>
public sealed class PetStateMachine
{
    private const double MaxDeltaSeconds = 0.10;
    private const double GravityDipPerSec2 = 1750.0;
    private const double MaxFallSpeedDipPerSec = 4200.0;
    private const double MaxThrowSpeedDipPerSec = 4200.0;
    private const double DragSampleWindowSeconds = 0.095;
    private const double WallBounceRestitution = 0.74;
    private const double CeilingBounceRestitution = 0.64;
    private const double FloorBounceRestitution = 0.50;
    private const double MinVerticalBounceDipPerSec = 310.0;
    private const double GroundFrictionDipPerSec2 = 1150.0;
    private const double WallCatchMaxSpeedDipPerSec = 380.0;
    private const double PettingWindowSeconds = 0.85;

    private readonly IRandomSource _random;
    private readonly AnimationPlayer _animation = new();
    private readonly (double X, double Y, double TimeSec)[] _dragSamples = new (double, double, double)[12];

    private CharacterManifest _manifest;
    private AppSettings _settings;

    private double _x;
    private double _y;
    private double _vx;
    private double _vy;
    private double _rotationRad;
    private double _angularVelRad;
    private bool _isSlidingOnSurface;
    private int _bounceCountThisFall;
    private double _justWallHoppedCooldown;
    private double _impactDialogueCooldown;
    private double _walkTargetX;
    private double _stateTimer;
    private double _stateDuration;
    private double _dragOffsetX;
    private double _dragOffsetY;
    private double _dragDirAccumX;
    private double _dragElapsedSec;
    private int _dragSampleHead;
    private int _dragSampleCount;
    private bool _climbRightWall;
    private int _climbDirection = -1;
    private double _climbTargetY;

    // Window Rider + Shake-to-Fling state.
    private nint _attachedWindowHwnd;
    private ScreenRect _attachedWindowBounds;
    private nint _winReattachIgnoreHwnd;
    private double _winReattachCooldown;
    private int _winShakeLastDir;
    private int _winShakeReversals;
    private double _winShakeResetTimer;

    // Cursor Chase & Fast-Slash Dodge state.
    private bool _chasingCursor;
    private bool _cursorApproachMode;
    private double _cursorChaseElapsed;
    private double _cursorChaseCooldown;
    private double _cursorDodgeCooldown;

    // Interactive Cursor Carry / Shove-Slide / Parabolic Throw & High-Leap state (zero teleportation, auto-releases on user input).
    private bool _cursorGrabActive;
    private bool _cursorGrabInMidAir;
    private bool _cursorLeapingToCatch;
    private bool _cursorLaunchActive;
    private double _cursorGrabElapsed;
    private double _cursorGrabDuration;
    private double _cursorGrabCooldown;
    private double _cursorGrabStartY;
    private double _cursorGrabLatchOffsetX;
    private double _cursorGrabTargetX;
    private double _cursorGrabDirection;
    private double _cursorLaunchElapsed;
    private double _cursorLaunchDuration;
    private double _cursorLaunchX;
    private double _cursorLaunchY;
    private double _cursorVx;
    private double _cursorVy;
    private double _cursorHoverStillSec;
    private double _cursorAnywhereStillSec;
    private double _cursorStillRefX;
    private double _cursorStillRefY;

    // Audio Beat Vibe state (visual-only rhythmic bounce/tilt driven by CoreAudio peak output).
    private double _audioAvgEnergy;
    private double _audioSmoothEnergy;
    private double _audioBeatImpulse;
    private double _audioBeatCooldown;
    private double _audioBeatSign = 1.0;
    private double _audioGroovePhase;
    private double _audioVisualLiftPx;
    private double _audioVisualTiltRad;

    // Petting gesture accumulator (horizontal reversals over the pet while hovering).
    private double _lastHoverX;
    private double _lastHoverDelta;
    private int _hoverReversals;
    private double _hoverResetTimer;
    private double _pettingCooldown;
    private bool _hasHoverBaseline;

    /// <summary>Fired when an interaction warrants a dialogue bubble.</summary>
    public event Action<PetInteractionEvent>? InteractionTriggered;

    /// <summary>Fired when the active pet position should be persisted (e.g. after pinning/dragging).</summary>
    public event Action<double, double>? PositionCommitted;

    /// <summary>Current FSM state.</summary>
    public PetState State { get; private set; } = PetState.Idle;

    /// <summary>True when facing right; false when mirrored left.</summary>
    public bool FacingRight { get; private set; } = true;

    private string? _lastSpecialClipKey;

    /// <summary>Whether the currently active clip permits horizontal mirroring.</summary>
    public bool CurrentClipAllowsFlipX => _animation.AllowFlipX;

    /// <summary>Window handle the pet is currently perched on, or zero if on taskbar/air.</summary>
    public nint AttachedWindowHandle => _attachedWindowHwnd;

    /// <summary>True on ticks where an attached application window moved.</summary>
    public bool IsRidingMovingWindow { get; private set; }

    /// <summary>True while active audio playback is driving a beat vibe animation.</summary>
    public bool IsAudioVibing { get; private set; }

    /// <summary>True while this pet is actively carrying, shoving, or launching the OS mouse cursor.</summary>
    public bool IsControllingCursor => _cursorGrabActive;

    /// <summary>Active physical cursor interaction mode while <see cref="IsControllingCursor"/> is true.</summary>
    public CursorInteractionStyle ActiveCursorStyle { get; private set; } = CursorInteractionStyle.None;

    /// <summary>Desired physical cursor coordinate while active push/tug/launch is underway, or null.</summary>
    public (double X, double Y)? DesiredCursorPosition { get; private set; }

    /// <summary>Bottom-center X coordinate in physical screen pixels.</summary>
    public double BottomCenterX => _x;

    /// <summary>Bottom-center Y coordinate in physical screen pixels.</summary>
    public double BottomCenterY => _y;

    /// <summary>Current horizontal velocity in physical pixels per second.</summary>
    public double VelocityX => _vx;

    /// <summary>Current vertical velocity in physical pixels per second.</summary>
    public double VelocityY => _vy;

    /// <summary>Whether the active character manifest defines at least one special animation clip.</summary>
    public bool SupportsSpecialClips => HasSpecialClips;

    /// <summary>Target playback cadence of the current animation clip.</summary>
    public double TargetClipFps => _animation.CurrentFps;

    /// <summary>Initializes the state machine.</summary>
    public PetStateMachine(CharacterManifest manifest, AppSettings settings, MonitorDescriptor initialMonitor, IRandomSource random)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _random = random ?? throw new ArgumentNullException(nameof(random));

        InitializePosition(initialMonitor);
        EnterState(PetState.Idle, forceRestart: true);
    }

    /// <summary>Replaces the active character pack without resetting position.</summary>
    public void SetCharacter(CharacterManifest manifest)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _animation.SetClip(_manifest, StateToClipKey(State), "idle", forceRestart: true);
    }

    /// <summary>Applies updated user settings.</summary>
    public void ApplySettings(AppSettings settings, MonitorDescriptor currentMonitor)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        if (!_settings.EnableCursorControl || _settings.ClickThrough || _settings.MovementMode == MovementMode.Pinned)
        {
            CancelCursorGrab(cooldownSec: 4.0);
        }

        if (_settings.MovementMode == MovementMode.Pinned && State == PetState.Walk)
        {
            EnterState(PetState.Idle);
        }

        EnsureInsideMonitor(currentMonitor);
    }

    /// <summary>Cancels an active cursor push/tug cleanly from host safety checks.</summary>
    public void AbortCursorControl(double cooldownSec = 10.0) => CancelCursorGrab(cooldownSec);

    /// <summary>Moves the pet cleanly to the center-bottom of the specified monitor.</summary>
    public void SummonToCenter(MonitorDescriptor monitor)
    {
        CancelCursorGrab(cooldownSec: 4.0);
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _attachedWindowHwnd = nint.Zero;
        _x = monitor.WorkArea.Left + (monitor.WorkArea.Width * 0.5);
        _y = monitor.WorkArea.Bottom;
        EnterState(PetState.Happy, forceRestart: true);
        PositionCommitted?.Invoke(_x, _y);
    }

    /// <summary>Places a pet cleanly at a chosen coordinate without persisting primary position.</summary>
    public void PlaceAt(double physicalX, double physicalY, bool facingRight, MonitorDescriptor monitor)
    {
        CancelCursorGrab(cooldownSec: 0.0);
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _attachedWindowHwnd = nint.Zero;
        FacingRight = facingRight;
        _x = physicalX;
        _y = physicalY;
        EnsureInsideMonitor(monitor);
        EnterState(PetState.Idle, forceRestart: true);
    }

    /// <summary>Returns approximate collision extents in physical pixels at the given DPI.</summary>
    public (double HalfWidth, double Height) GetCollisionExtents(double dpiScale)
    {
        double dpi = Math.Max(0.5, dpiScale);
        return (GetScaledHalfWidth(dpi), _manifest.FrameHeight * _settings.Scale * dpi);
    }

    /// <summary>Applies an elastic collision knockback impulse from another pet in the squad.</summary>
    public void ApplyCompanionKnockback(double impulseVx, double impulseVy, MonitorDescriptor monitor, bool allowLaunchFall, bool emitBubble)
    {
        if (State == PetState.Drag)
        {
            return;
        }

        CancelCursorGrab(cooldownSec: 6.0);
        double dpi = Math.Max(0.5, monitor.DpiScale);
        _chasingCursor = false;

        if (allowLaunchFall && _settings.MovementMode == MovementMode.FreeRoam && _settings.EnableGravity)
        {
            _attachedWindowHwnd = nint.Zero;
            _vx = Math.Clamp(impulseVx, -MaxThrowSpeedDipPerSec, MaxThrowSpeedDipPerSec);
            _vy = Math.Clamp(impulseVy, -MaxThrowSpeedDipPerSec, -240.0 * dpi);
            FacingRight = _vx < 0;
            _angularVelRad = (Math.Abs(_vx) > 20.0 ? Math.Sign(_vx) : 1.0) * Math.Clamp(Hypot(_vx, _vy) / (210.0 * dpi), 3.0, 14.0);
            _isSlidingOnSurface = false;
            EnterState(PetState.Fall, forceRestart: true);
        }
        else
        {
            FacingRight = impulseVx < 0;
            EnterState(PetState.Surprised, forceRestart: true);
        }

        if (emitBubble && _impactDialogueCooldown <= 0)
        {
            _impactDialogueCooldown = 2.8;
            InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Click));
        }
    }

    /// <summary>Deflects mid-air or sliding velocity cleanly after colliding with another pet.</summary>
    public void DeflectVelocityAfterHit(double newVx, double newVy, MonitorDescriptor monitor)
    {
        if (State == PetState.Drag)
        {
            return;
        }

        double dpi = Math.Max(0.5, monitor.DpiScale);
        _vx = Math.Clamp(newVx, -MaxThrowSpeedDipPerSec, MaxThrowSpeedDipPerSec);
        _vy = Math.Clamp(newVy, -MaxThrowSpeedDipPerSec, MaxThrowSpeedDipPerSec);
        if (State == PetState.Fall)
        {
            _angularVelRad = (Math.Abs(_vx) > 20.0 ? Math.Sign(_vx) : 1.0) * Math.Clamp(Hypot(_vx, _vy) / (220.0 * dpi), 2.5, 16.0);
        }
    }

    /// <summary>Stops horizontal walk gently to face and greet a passing companion pet.</summary>
    public void TriggerCompanionGreeting(double otherX, bool playSpecial, bool emitGreetBubble)
    {
        if (State is PetState.Drag or PetState.Fall or PetState.Climb)
        {
            return;
        }

        _vx = 0;
        _chasingCursor = false;
        FacingRight = otherX >= _x;
        PetState greetingState = playSpecial && HasSpecialClips
            ? PetState.Action
            : (_manifest.Animations.ContainsKey("wave") ? PetState.Wave : PetState.Happy);
        EnterState(greetingState, forceRestart: true);

        if (emitGreetBubble)
        {
            InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Greet));
        }
    }

    /// <summary>Advances physics, AI transitions, and frame playback.</summary>
    /// <returns>Current pose snapshot for rendering.</returns>
    public PetPose Step(
        double dtSeconds,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms = null,
        IReadOnlyList<WindowPlatformInfo>? windowInfos = null,
        WindowPlatformInfo? attachedWindowState = null,
        CursorSnapshot? cursor = null,
        double audioPeakLevel = 0.0,
        bool allowCursorControl = true)
    {
        // Clamp delta time to prevent teleporting after OS sleep/freeze.
        double dt = Math.Clamp(dtSeconds, 0.0, MaxDeltaSeconds);
        IsRidingMovingWindow = false;
        double dpi = Math.Max(0.5, monitor.DpiScale);
        double margin = GetScaledHalfWidth(dpi);

        if (_pettingCooldown > 0)
        {
            _pettingCooldown = Math.Max(0, _pettingCooldown - dt);
        }

        if (_justWallHoppedCooldown > 0)
        {
            _justWallHoppedCooldown = Math.Max(0, _justWallHoppedCooldown - dt);
        }

        if (_impactDialogueCooldown > 0)
        {
            _impactDialogueCooldown = Math.Max(0, _impactDialogueCooldown - dt);
        }

        if (_winReattachCooldown > 0)
        {
            _winReattachCooldown = Math.Max(0, _winReattachCooldown - dt);
            if (_winReattachCooldown <= 0)
            {
                _winReattachIgnoreHwnd = nint.Zero;
            }
        }

        if (_winShakeResetTimer > 0)
        {
            _winShakeResetTimer -= dt;
            if (_winShakeResetTimer <= 0)
            {
                _winShakeReversals = 0;
                _winShakeLastDir = 0;
            }
        }

        if (_cursorChaseCooldown > 0)
        {
            _cursorChaseCooldown = Math.Max(0, _cursorChaseCooldown - dt);
        }

        if (_cursorDodgeCooldown > 0)
        {
            _cursorDodgeCooldown = Math.Max(0, _cursorDodgeCooldown - dt);
        }

        if (_cursorGrabCooldown > 0)
        {
            _cursorGrabCooldown = Math.Max(0, _cursorGrabCooldown - dt);
        }

        if (_hoverResetTimer > 0)
        {
            _hoverResetTimer -= dt;
            if (_hoverResetTimer <= 0)
            {
                _hoverReversals = 0;
                _hasHoverBaseline = false;
            }
        }

        UpdateAttachedWindowRider(dt, dpi, margin, monitor, windowInfos, attachedWindowState);

        _stateTimer += dt;

        if (_cursorGrabActive)
        {
            if (StepActiveCursorGrab(dt, dpi, margin, monitor, windowPlatforms, windowInfos, cursor, allowCursorControl))
            {
                _animation.Advance(dt, ComputeAnimationSpeedMultiplier());
                UpdateAudioBeatVibe(dt, dpi, audioPeakLevel);
                return CurrentPose;
            }
        }
        else if (_cursorLeapingToCatch)
        {
            StepFallAndBounce(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
            TryCatchCursorDuringLeap(dt, dpi, monitor, cursor, allowCursorControl);
            _animation.Advance(dt, ComputeAnimationSpeedMultiplier());
            UpdateAudioBeatVibe(dt, dpi, audioPeakLevel);
            return CurrentPose;
        }
        else if (TryHandleFastCursorDodge(dpi, margin, monitor, windowPlatforms, windowInfos, cursor))
        {
            _animation.Advance(dt);
            return CurrentPose;
        }
        else
        {
            TryStartHoverCursorGrab(dt, dpi, margin, monitor, cursor, allowCursorControl);
        }

        switch (State)
        {
            case PetState.Idle:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
                if (State == PetState.Idle && _stateTimer >= _stateDuration)
                {
                    ChooseNextAutonomousState(monitor, windowPlatforms, windowInfos, cursor, allowCursorControl);
                }
                break;

            case PetState.Walk:
                if (_settings.MovementMode == MovementMode.Pinned)
                {
                    _chasingCursor = false;
                    EnterState(PetState.Idle);
                    break;
                }

                (double surfLeft, double surfRight, bool isTaskbar) = ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
                double minWalkX = surfLeft + margin;
                double maxWalkX = Math.Max(minWalkX, surfRight - margin);

                if (_chasingCursor)
                {
                    _cursorChaseElapsed += dt;
                    if (cursor is { IsValid: true } c &&
                        ((_cursorApproachMode && allowCursorControl && !c.AnyButtonDown) || Math.Abs(c.Y - _y) <= 320.0 * dpi))
                    {
                        double stopOffset = _cursorApproachMode
                            ? 0.0
                            : (c.X >= _x ? -44.0 * dpi : 44.0 * dpi);
                        _walkTargetX = Math.Clamp(c.X + stopOffset, minWalkX, maxWalkX);
                    }
                }

                _walkTargetX = Math.Clamp(_walkTargetX, minWalkX, maxWalkX);

                double walkMult = _chasingCursor ? (_cursorApproachMode ? 3.15 : 1.95) : 1.0;
                double speedPx = _settings.WalkSpeedDipPerSec * dpi * walkMult;
                double diff = _walkTargetX - _x;
                if (Math.Abs(diff) <= Math.Max(4.0, speedPx * dt))
                {
                    _x = _walkTargetX;
                    _vx = 0;

                    if (_chasingCursor)
                    {
                        bool wasApproach = _cursorApproachMode;
                        _chasingCursor = false;
                        _cursorApproachMode = false;

                        double spriteTopAtArrival = _y - (_manifest.FrameHeight * _settings.Scale * dpi * _manifest.Anchor.Y);
                        if (allowCursorControl && CanStartCursorGrab(cursor, dpi, allowHighAltitude: true) &&
                            (wasApproach || _random.NextDouble() < 0.72))
                        {
                            CursorSnapshot arrivedCursor = cursor!.Value;
                            if (arrivedCursor.Y < spriteTopAtArrival - (65.0 * dpi) &&
                                _settings.EnableGravity &&
                                _settings.MovementMode == MovementMode.FreeRoam)
                            {
                                StartCursorLeap(arrivedCursor, dpi, monitor);
                            }
                            else
                            {
                                StartCursorGrab(arrivedCursor, dpi, monitor);
                            }
                        }
                        else
                        {
                            PetState pounceState = HasSpecialClips && _random.NextDouble() < 0.45 ? PetState.Action : PetState.Happy;
                            EnterState(pounceState, forceRestart: true);
                        }
                        break;
                    }

                    bool nearScreenLeft = isTaskbar && Math.Abs(_x - minWalkX) <= 8.0 * dpi;
                    bool nearScreenRight = isTaskbar && Math.Abs(_x - maxWalkX) <= 8.0 * dpi;
                    if ((nearScreenLeft || nearScreenRight) && CanStartWallClimb() && _random.NextDouble() < 0.55)
                    {
                        StartWallClimb(nearScreenRight, monitor);
                    }
                    else
                    {
                        EnterPostWalkRestingState();
                    }
                }
                else if (_chasingCursor && _cursorChaseElapsed >= 12.0)
                {
                    // Timeout cleanly at current coordinate without teleporting.
                    _vx = 0;
                    _chasingCursor = false;
                    _cursorApproachMode = false;
                    EnterState(PetState.Idle);
                }
                else
                {
                    FacingRight = diff > 0;
                    _animation.SetClip(_manifest, StateToClipKey(PetState.Walk), "walk");
                    _vx = FacingRight ? speedPx : -speedPx;
                    _x = Math.Clamp(_x + (_vx * dt), minWalkX, maxWalkX);
                }

                EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
                break;

            case PetState.Sit:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
                if (State == PetState.Sit && _stateTimer >= _stateDuration)
                {
                    ChoosePostSitState();
                }
                break;

            case PetState.Sleep:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
                if (State == PetState.Sleep && _stateTimer >= _stateDuration)
                {
                    EnterState(PetState.Idle);
                }
                break;

            case PetState.Climb:
                double climbSpeedPx = 88.0 * dpi;
                double edgeInset = Math.Max(14.0 * dpi, margin * 0.68);
                _x = _climbRightWall
                    ? monitor.WorkArea.Right - edgeInset
                    : monitor.WorkArea.Left + edgeInset;
                FacingRight = _climbRightWall;
                _y += _climbDirection * climbSpeedPx * dt;

                if (_climbDirection > 0)
                {
                    if (_y >= monitor.WorkArea.Bottom)
                    {
                        _y = monitor.WorkArea.Bottom;
                        _vx = 0;
                        _vy = 0;
                        EnterState(PetState.Idle);
                        PositionCommitted?.Invoke(_x, _y);
                    }
                    else if (_y >= _climbTargetY || _stateTimer >= _stateDuration)
                    {
                        _vx = (_climbRightWall ? -1.0 : 1.0) * 145.0 * dpi;
                        _vy = -90.0 * dpi;
                        _justWallHoppedCooldown = 0.45;
                        FacingRight = !_climbRightWall;
                        EnterState(PetState.Fall, forceRestart: true);
                    }
                }
                else
                {
                    double topLimit = monitor.WorkArea.Top + GetScaledHalfHeight(dpi) * 1.4;
                    if (_y <= Math.Max(_climbTargetY, topLimit) || _stateTimer >= _stateDuration)
                    {
                        // Hop gracefully inward off the wall back toward windows/taskbar.
                        _vx = (_climbRightWall ? -1.0 : 1.0) * 165.0 * dpi;
                        _vy = -120.0 * dpi;
                        _justWallHoppedCooldown = 0.45;
                        FacingRight = !_climbRightWall;
                        EnterState(PetState.Fall, forceRestart: true);
                    }
                }
                break;

            case PetState.Fall:
                StepFallAndBounce(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
                break;

            case PetState.Happy:
            case PetState.Surprised:
            case PetState.Action:
            case PetState.Wave:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
                bool animationDone = _animation.CurrentClipLoops
                    ? _stateTimer >= _stateDuration
                    : (_animation.IsOneShotCompleted && _stateTimer >= _stateDuration);
                if (animationDone && State != PetState.Fall)
                {
                    EnterState(PetState.Idle);
                }
                break;

            case PetState.Drag:
                // Position controlled directly by cursor in UpdateDrag.
                break;
        }

        _animation.Advance(dt, ComputeAnimationSpeedMultiplier());
        UpdateAudioBeatVibe(dt, dpi, audioPeakLevel);
        return CurrentPose;
    }

    private double ComputeAnimationSpeedMultiplier()
    {
        if (_cursorGrabActive && !_cursorGrabInMidAir && !_cursorLaunchActive && State == PetState.Walk)
        {
            return ActiveCursorStyle == CursorInteractionStyle.Carry ? 2.15 : 2.60;
        }

        if (_chasingCursor && State == PetState.Walk)
        {
            return _cursorApproachMode ? 2.40 : 1.85;
        }

        return 1.0;
    }

    /// <summary>Current pose without advancing time.</summary>
    public PetPose CurrentPose => new(
        _x,
        _y - _audioVisualLiftPx,
        FacingRight,
        State,
        _animation.CurrentClipKey,
        _animation.CurrentFrameIndex,
        _animation.CurrentRow,
        _animation.CurrentColumn,
        _animation.CurrentSheet,
        _rotationRad + _audioVisualTiltRad);

    /// <summary>Begins dragging from cursor screen coordinate.</summary>
    public void StartDrag(double cursorX, double cursorY)
    {
        CancelCursorGrab(cooldownSec: 8.0);
        _dragOffsetX = _x - cursorX;
        _dragOffsetY = _y - cursorY;
        _dragDirAccumX = 0;
        _dragElapsedSec = 0;
        _dragSampleHead = 0;
        _dragSampleCount = 0;
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _isSlidingOnSurface = false;
        _bounceCountThisFall = 0;
        _audioBeatImpulse = 0;
        _audioVisualLiftPx = 0;
        _audioVisualTiltRad = 0;
        IsAudioVibing = false;
        RecordDragSample(_x, _y, 0);
        EnterState(PetState.Drag, forceRestart: true);
        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Drag));
    }

    /// <summary>Updates position smoothly while dragged by the user's cursor.</summary>
    public void UpdateDrag(double cursorX, double cursorY, double dtSeconds)
    {
        if (State != PetState.Drag)
        {
            return;
        }

        double newX = cursorX + _dragOffsetX;
        double newY = cursorY + _dragOffsetY;
        double dx = newX - _x;
        double dy = newY - _y;
        double safeDt = Math.Clamp(dtSeconds, 0.0005, 0.25);
        _dragElapsedSec += safeDt;

        if (dtSeconds > 0.0005)
        {
            double maxInst = _settings.EnableThrowBounce ? MaxThrowSpeedDipPerSec * 2.0 : 1200.0;
            double instVx = Math.Clamp(dx / dtSeconds, -maxInst, maxInst);
            double instVy = Math.Clamp(dy / dtSeconds, -maxInst, maxInst);
            double alpha = 1.0 - Math.Exp(-dtSeconds * 22.0);
            _vx += (instVx - _vx) * alpha;
            _vy += (instVy - _vy) * alpha;

            if (_settings.EnableThrowBounce)
            {
                double targetTilt = Math.Clamp(_vx / 2800.0, -0.45, 0.45);
                double tiltAlpha = 1.0 - Math.Exp(-safeDt * 18.0);
                _rotationRad += (targetTilt - _rotationRad) * tiltAlpha;
            }
            else
            {
                _rotationRad = 0;
            }

            if (Math.Abs(dx) > 0.5)
            {
                _dragDirAccumX = Math.Sign(dx) == Math.Sign(_dragDirAccumX)
                    ? _dragDirAccumX + dx
                    : dx;
                if (Math.Abs(_dragDirAccumX) >= 14.0 && Math.Abs(_vx) > 180.0)
                {
                    FacingRight = _vx > 0;
                }
            }
        }

        _x = newX;
        _y = newY;
        RecordDragSample(newX, newY, _dragElapsedSec);
    }

    /// <summary>Releases drag and either grabs a wall, launches with throw velocity &amp; spin, or settles cleanly.</summary>
    public void EndDrag(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms = null,
        double secondsSinceLastMove = 0.0,
        IReadOnlyList<WindowPlatformInfo>? windowInfos = null)
    {
        if (State != PetState.Drag)
        {
            return;
        }

        double dpi = Math.Max(0.5, monitor.DpiScale);
        _isSlidingOnSurface = false;
        _bounceCountThisFall = 0;

        if (!_settings.EnableThrowBounce || _settings.MovementMode != MovementMode.FreeRoam)
        {
            _vx = 0;
            _vy = 0;
            _rotationRad = 0;
            _angularVelRad = 0;
        }
        else if (secondsSinceLastMove > 0.14)
        {
            _vx = 0;
            _vy = 0;
            _angularVelRad = 0;
        }
        else
        {
            (double throwVx, double throwVy) = ComputeThrowVelocity(dpi);
            _vx = throwVx;
            _vy = throwVy;

            double throwSpeed = Hypot(_vx, _vy);
            if (Math.Abs(_vx) > 140.0 * dpi)
            {
                FacingRight = _vx > 0;
            }

            if (throwSpeed >= 460.0 * dpi)
            {
                double dir = Math.Abs(_vx) > 80.0 * dpi ? Math.Sign(_vx) : (_random.NextDouble() < 0.5 ? -1.0 : 1.0);
                _angularVelRad = dir * Math.Clamp(throwSpeed / (165.0 * dpi), 3.0, 22.0);
            }
            else
            {
                _angularVelRad = 0;
            }
        }

        double halfW = GetScaledHalfWidth(dpi);
        double wallSnapPx = halfW + (22.0 * dpi);

        bool nearLeftWall = (_x - monitor.WorkArea.Left) <= wallSnapPx;
        bool nearRightWall = (monitor.WorkArea.Right - _x) <= wallSnapPx;
        double launchSpeed = Hypot(_vx, _vy);

        ClampHorizontal(monitor);
        if (_y > monitor.WorkArea.Bottom)
        {
            _y = monitor.WorkArea.Bottom;
        }

        // Only attach to wall immediately when placed gently near the edge; strong throws smash & bounce off.
        if (_settings.MovementMode == MovementMode.FreeRoam &&
            (nearLeftWall || nearRightWall) &&
            _y < monitor.WorkArea.Bottom - (48.0 * dpi) &&
            launchSpeed < 440.0 * dpi &&
            CanStartWallClimb())
        {
            StartWallClimb(nearRightWall, monitor, allowDown: false);
            return;
        }

        if (_settings.EnableGravity && _settings.MovementMode == MovementMode.FreeRoam)
        {
            if (_y >= monitor.WorkArea.Bottom - 2 && _settings.EnableThrowBounce && (_vy < -180.0 * dpi || Math.Abs(_vx) > 160.0 * dpi))
            {
                if (_vy >= 0 && Math.Abs(_vx) > 160.0 * dpi)
                {
                    _vy = -Math.Min(420.0 * dpi, Math.Abs(_vx) * 0.25);
                }
                EnterState(PetState.Fall, forceRestart: true);
                return;
            }

            if (_settings.PerchOnWindows && (windowPlatforms is not null || windowInfos is not null) &&
                launchSpeed < 340.0 * dpi &&
                TryFindLandingWindow(_y - 16.0, _y + 16.0, _x, halfW, monitor, windowPlatforms, windowInfos, out double snapY, out WindowPlatformInfo snapWin))
            {
                _y = snapY;
                _vx = 0;
                _vy = 0;
                _rotationRad = 0;
                _angularVelRad = 0;
                AttachToWindow(snapWin);
                EnterState(PetState.Idle, forceRestart: true);
                PositionCommitted?.Invoke(_x, _y);
                return;
            }

            if (_y < monitor.WorkArea.Bottom - 2 || (_settings.EnableThrowBounce && launchSpeed >= 180.0 * dpi))
            {
                EnterState(PetState.Fall, forceRestart: true);
                return;
            }
        }

        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _y = Math.Clamp(_y, monitor.WorkArea.Top + GetScaledHalfHeight(dpi), monitor.WorkArea.Bottom);
        EnterState(PetState.Idle, forceRestart: true);
        PositionCommitted?.Invoke(_x, _y);
    }

    /// <summary>Handles a single left click on opaque pixels.</summary>
    public void HandleClick()
    {
        if (State == PetState.Drag)
        {
            return;
        }

        CancelCursorGrab(cooldownSec: 8.0);
        if (State == PetState.Sleep)
        {
            EnterState(PetState.Surprised, forceRestart: true);
        }
        else
        {
            EnterState(PetState.Happy, forceRestart: true);
        }

        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Click));
    }

    /// <summary>Handles a double click on opaque pixels.</summary>
    public void HandleDoubleClick()
    {
        if (State == PetState.Drag)
        {
            return;
        }

        PetState target = HasSpecialClips ? PetState.Action : PetState.Happy;
        EnterState(target, forceRestart: true);
        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Pet));
    }

    /// <summary>Detects back-and-forth petting strokes across the character.</summary>
    public void NotifyMouseHoverMove(double cursorX)
    {
        if (State is PetState.Drag or PetState.Fall || _pettingCooldown > 0)
        {
            return;
        }

        if (!_hasHoverBaseline)
        {
            _lastHoverX = cursorX;
            _lastHoverDelta = 0;
            _hoverReversals = 0;
            _hoverResetTimer = PettingWindowSeconds;
            _hasHoverBaseline = true;
            return;
        }

        double delta = cursorX - _lastHoverX;
        if (Math.Abs(delta) < 6.0)
        {
            return;
        }

        if (_lastHoverDelta != 0 && Math.Sign(delta) != Math.Sign(_lastHoverDelta))
        {
            _hoverReversals++;
            _hoverResetTimer = PettingWindowSeconds;
            if (_hoverReversals >= 3)
            {
                _hoverReversals = 0;
                _hasHoverBaseline = false;
                _pettingCooldown = 3.5;
                EnterState(PetState.Happy, forceRestart: true);
                InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Pet));
                return;
            }
        }

        _lastHoverDelta = delta;
        _lastHoverX = cursorX;
    }

    /// <summary>Plays a friendly wave or happy animation without raising the periodic break dialogue.</summary>
    public void TriggerAttentionWave()
    {
        if (State is PetState.Drag or PetState.Fall)
        {
            return;
        }

        PetState target = _manifest.Animations.ContainsKey("wave") ? PetState.Wave : PetState.Happy;
        EnterState(target, forceRestart: true);
    }

    /// <summary>Plays a friendly wave animation and fires a break reminder prompt.</summary>
    public void TriggerBreakReminder()
    {
        if (State is PetState.Drag or PetState.Fall)
        {
            return;
        }

        TriggerAttentionWave();
        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.BreakReminder, IsBreakReminder: true));
    }

    /// <summary>Clamps pet bounds into the provided monitor work area (e.g. after taskbar resize).</summary>
    public void EnsureInsideMonitor(MonitorDescriptor monitor)
    {
        if (State is PetState.Drag or PetState.Climb)
        {
            return;
        }

        ClampHorizontal(monitor);
        double minY = monitor.WorkArea.Top + GetScaledHalfHeight(monitor.DpiScale);
        if (_settings.MovementMode == MovementMode.FreeRoam && _settings.EnableGravity && State != PetState.Fall && !_settings.PerchOnWindows)
        {
            _y = monitor.WorkArea.Bottom;
        }
        else
        {
            _y = Math.Clamp(_y, minY, monitor.WorkArea.Bottom);
        }
    }

    private void InitializePosition(MonitorDescriptor monitor)
    {
        if (_settings.HasSavedPosition && monitor.WorkArea.Contains((int)Math.Round(_settings.SavedX), (int)Math.Round(_settings.SavedY) - 10))
        {
            _x = _settings.SavedX;
            _y = _settings.MovementMode == MovementMode.Pinned ? _settings.SavedY : monitor.WorkArea.Bottom;
        }
        else
        {
            _x = monitor.WorkArea.Right - Math.Max(140.0, GetScaledHalfWidth(monitor.DpiScale) * 2.2);
            _y = monitor.WorkArea.Bottom;
        }

        ClampHorizontal(monitor);
    }

    private void ChooseNextAutonomousState(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor,
        bool allowCursorControl)
    {
        bool canSpecial = _settings.AllowIdleActions && HasSpecialClips;
        if (_settings.MovementMode == MovementMode.Pinned)
        {
            double rollPinned = _random.NextDouble();
            double specialCutoff = _settings.ActivityFrequency switch
            {
                ActivityFrequency.Relaxed => 0.25,
                ActivityFrequency.Lively => 0.62,
                _ => 0.45
            };
            double sitCutoff = _settings.ActivityFrequency switch
            {
                ActivityFrequency.Relaxed => 0.70,
                ActivityFrequency.Lively => 0.84,
                _ => 0.75
            };
            double sleepCutoff = _settings.ActivityFrequency switch
            {
                ActivityFrequency.Relaxed => 0.85,
                ActivityFrequency.Lively => 0.88,
                _ => 0.85
            };

            if (canSpecial && rollPinned < specialCutoff)
            {
                EnterState(PetState.Action);
            }
            else if (rollPinned < sitCutoff)
            {
                EnterState(PetState.Sit);
            }
            else if (rollPinned < sleepCutoff)
            {
                EnterState(PetState.Sleep);
            }
            else
            {
                EnterState(PetState.Idle);
            }
            return;
        }

        double roll = _random.NextDouble();
        bool canWalk = _manifest.Animations.ContainsKey("walk") || _manifest.Animations.ContainsKey("walkLeft");
        double walkProb = canWalk
            ? _settings.ActivityFrequency switch
            {
                ActivityFrequency.Relaxed => 0.38,
                ActivityFrequency.Lively => 0.44,
                _ => 0.44
            }
            : 0.0;
        double actionProb = canSpecial
            ? _settings.ActivityFrequency switch
            {
                ActivityFrequency.Relaxed => 0.16,
                ActivityFrequency.Lively => 0.40,
                _ => 0.30
            }
            : 0.0;
        double sitProb = _settings.ActivityFrequency switch
        {
            ActivityFrequency.Relaxed => 0.30,
            ActivityFrequency.Lively => 0.12,
            _ => 0.18
        };

        if (roll < walkProb)
        {
            (double surfLeft, double surfRight, bool isTaskbar) = ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
            double dpi = Math.Max(0.5, monitor.DpiScale);
            double margin = GetScaledHalfWidth(dpi) + (16.0 * dpi);
            double minX = surfLeft + margin;
            double maxX = Math.Max(minX, surfRight - margin);
            double span = maxX - minX;
            double climbBias = _settings.ActivityFrequency == ActivityFrequency.Lively ? 0.32 : 0.22;

            // Playful Cursor Chase: if cursor is on this monitor nearby (or anywhere when cursor control is on), sprint to it!
            double chaseProb = _settings.EnableCursorControl && allowCursorControl ? 0.52 : 0.28;
            double chaseMaxVert = _settings.EnableCursorControl && allowCursorControl ? monitor.WorkArea.Height : 280.0 * dpi;
            if ((_settings.EnableCursorPlay || (_settings.EnableCursorControl && allowCursorControl)) &&
                _cursorChaseCooldown <= 0 &&
                cursor is { IsValid: true } c &&
                !c.AnyButtonDown &&
                c.X >= minX && c.X <= maxX &&
                Math.Abs(c.Y - _y) <= chaseMaxVert &&
                Math.Abs(c.X - _x) >= 65.0 * dpi &&
                _random.NextDouble() < chaseProb)
            {
                bool approachToGrab = _settings.EnableCursorControl && allowCursorControl && !_settings.ClickThrough && _cursorGrabCooldown <= 0;
                double stopOffset = approachToGrab ? 0.0 : (c.X >= _x ? -44.0 * dpi : 44.0 * dpi);
                _walkTargetX = Math.Clamp(c.X + stopOffset, minX, maxX);
                _chasingCursor = true;
                _cursorApproachMode = approachToGrab;
                _cursorChaseElapsed = 0;
                _cursorChaseCooldown = approachToGrab ? 8.5 : 14.0;
            }
            // Occasionally walk all the way to the screen edge to climb!
            else if (isTaskbar && CanStartWallClimb() && _random.NextDouble() < climbBias && span > 40)
            {
                _walkTargetX = _x > (minX + span * 0.5) ? maxX : minX;
            }
            else
            {
                _walkTargetX = span > 20 ? minX + (_random.NextDouble() * span) : minX;
                if (Math.Abs(_walkTargetX - _x) < 40 * dpi && span > 100 * dpi)
                {
                    _walkTargetX = _x > (minX + (span * 0.5)) ? minX + (span * 0.2) : maxX - (span * 0.2);
                }
            }

            EnterState(PetState.Walk);
        }
        else if (roll < walkProb + actionProb)
        {
            EnterState(PetState.Action);
        }
        else if (roll < walkProb + actionProb + sitProb)
        {
            EnterState(PetState.Sit);
        }
        else
        {
            EnterState(PetState.Sleep);
        }
    }

    private void EnterPostWalkRestingState()
    {
        bool canSpecial = _settings.AllowIdleActions && HasSpecialClips;
        double roll = _random.NextDouble();
        if (canSpecial && roll < (_settings.ActivityFrequency == ActivityFrequency.Lively ? 0.35 : 0.22))
        {
            EnterState(PetState.Action);
            return;
        }

        double sitProb = _settings.ActivityFrequency switch
        {
            ActivityFrequency.Relaxed => 0.45,
            ActivityFrequency.Lively => 0.22,
            _ => 0.32
        };

        EnterState(roll < (0.22 + sitProb) ? PetState.Sit : PetState.Idle);
    }

    private void ChoosePostSitState()
    {
        bool canSpecial = _settings.AllowIdleActions && HasSpecialClips;
        double roll = _random.NextDouble();
        double sleepProb = _settings.ActivityFrequency switch
        {
            ActivityFrequency.Relaxed => 0.42,
            ActivityFrequency.Lively => 0.10,
            _ => 0.22
        };
        double actionProb = canSpecial
            ? _settings.ActivityFrequency switch
            {
                ActivityFrequency.Relaxed => 0.16,
                ActivityFrequency.Lively => 0.38,
                _ => 0.26
            }
            : 0.0;

        if (roll < sleepProb)
        {
            EnterState(PetState.Sleep);
        }
        else if (roll < sleepProb + actionProb)
        {
            EnterState(PetState.Action);
        }
        else
        {
            EnterState(PetState.Idle);
        }
    }

    private void EnterState(PetState newState, bool forceRestart = false)
    {
        State = newState;
        _stateTimer = 0;
        if (newState != PetState.Walk)
        {
            _chasingCursor = false;
            _cursorApproachMode = false;
        }
        if (newState != PetState.Fall)
        {
            _cursorLeapingToCatch = false;
        }
        if (newState is PetState.Drag or PetState.Climb or PetState.Fall)
        {
            _attachedWindowHwnd = nint.Zero;
        }
        if (newState is not (PetState.Drag or PetState.Fall))
        {
            _rotationRad = 0;
            _angularVelRad = 0;
            _isSlidingOnSurface = false;
        }

        string clipKey = newState == PetState.Action
            ? SelectNextSpecialClipKey()
            : StateToClipKey(newState);
        _animation.SetClip(_manifest, clipKey, "idle", forceRestart);

        double naturalDuration = _animation.CurrentClipNaturalDurationSeconds;
        _stateDuration = newState switch
        {
            PetState.Idle => GetIdleDuration(),
            PetState.Sit => GetSitDuration(),
            PetState.Sleep => GetSleepDuration(),
            PetState.Happy => _animation.CurrentClipLoops
                ? ComputeLoopDisplayDuration(naturalDuration, 2.2, 3.2, 4.5)
                : Math.Clamp(naturalDuration, 1.8, 6.0),
            PetState.Surprised => _animation.CurrentClipLoops
                ? ComputeLoopDisplayDuration(naturalDuration, 1.1, 1.6, 2.5)
                : Math.Clamp(naturalDuration, 1.0, 4.0),
            PetState.Action => _animation.CurrentClipLoops
                ? ComputeLoopDisplayDuration(naturalDuration, 2.4, 4.4, 4.9)
                : Math.Clamp(naturalDuration, 1.8, 12.0),
            PetState.Wave => _animation.CurrentClipLoops
                ? ComputeLoopDisplayDuration(naturalDuration, 3.5, 4.5, 4.9)
                : Math.Clamp(naturalDuration, 2.0, 6.0),
            PetState.Climb => 3.0 + (_random.NextDouble() * 2.5),
            _ => 8.0
        };
    }

    private double GetIdleDuration() => _settings.ActivityFrequency switch
    {
        ActivityFrequency.Relaxed => 3.0 + (_random.NextDouble() * 3.5),
        ActivityFrequency.Lively => 1.0 + (_random.NextDouble() * 1.4),
        _ => 1.8 + (_random.NextDouble() * 2.2)
    };

    private double GetSitDuration() => _settings.ActivityFrequency switch
    {
        ActivityFrequency.Relaxed => 4.5 + (_random.NextDouble() * 4.5),
        ActivityFrequency.Lively => 1.6 + (_random.NextDouble() * 1.8),
        _ => 2.5 + (_random.NextDouble() * 2.5)
    };

    private double GetSleepDuration() => _settings.ActivityFrequency switch
    {
        ActivityFrequency.Relaxed => 7.0 + (_random.NextDouble() * 6.0),
        ActivityFrequency.Lively => 3.0 + (_random.NextDouble() * 2.5),
        _ => 4.5 + (_random.NextDouble() * 3.5)
    };

    private double ComputeLoopDisplayDuration(double naturalDuration, double minTargetSeconds, double maxTargetSeconds, double hardCapSeconds)
    {
        if (naturalDuration <= 0.05)
        {
            return minTargetSeconds;
        }

        if (naturalDuration >= hardCapSeconds)
        {
            // Respect user-imported long GIF durations while keeping a reasonable upper bound.
            return Math.Min(naturalDuration, 12.0);
        }

        if (naturalDuration >= maxTargetSeconds)
        {
            return naturalDuration;
        }

        double desired = minTargetSeconds + (_random.NextDouble() * (maxTargetSeconds - minTargetSeconds));
        int loops = Math.Max(1, (int)Math.Round(desired / naturalDuration));
        double total = loops * naturalDuration;
        if (total > hardCapSeconds && loops > 1)
        {
            loops = Math.Max(1, (int)Math.Floor(hardCapSeconds / naturalDuration));
            total = loops * naturalDuration;
        }

        return Math.Clamp(total, naturalDuration, hardCapSeconds);
    }

    private bool HasSpecialClips => _manifest.GetSpecialClipKeys().Count > 0;

    private string SelectNextSpecialClipKey()
    {
        IReadOnlyList<string> specials = _manifest.GetSpecialClipKeys();
        if (specials.Count == 0)
        {
            return "idle";
        }

        if (specials.Count == 1)
        {
            _lastSpecialClipKey = specials[0];
            return specials[0];
        }

        List<string> candidates = specials
            .Where(k => !string.Equals(k, _lastSpecialClipKey, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (candidates.Count == 0)
        {
            candidates = specials.ToList();
        }

        string selected = candidates[_random.NextInt(0, candidates.Count)];
        _lastSpecialClipKey = selected;
        return selected;
    }

    private string StateToClipKey(PetState state) => state switch
    {
        PetState.Idle => "idle",
        PetState.Walk => !FacingRight && _manifest.Animations.ContainsKey("walkLeft")
            ? "walkLeft"
            : (_manifest.Animations.ContainsKey("walk") ? "walk" : "walkLeft"),
        PetState.Sit => "sit",
        PetState.Sleep => "sleep",
        PetState.Happy => "happy",
        PetState.Surprised => "surprised",
        PetState.Drag => "drag",
        PetState.Fall => "fall",
        PetState.Action => _manifest.Animations.ContainsKey("action") ? "action" : "idle",
        PetState.Wave => "wave",
        PetState.Climb => !FacingRight && _manifest.Animations.ContainsKey("climbLeft")
            ? "climbLeft"
            : (_manifest.Animations.ContainsKey("climb") ? "climb" : "climbLeft"),
        _ => "idle"
    };

    private bool CanStartWallClimb() =>
        _settings.MovementMode == MovementMode.FreeRoam &&
        _settings.AllowWallClimb &&
        (_manifest.Animations.ContainsKey("climb") || _manifest.Animations.ContainsKey("climbLeft"));

    private void StartWallClimb(bool rightWall, MonitorDescriptor monitor, bool allowDown = false)
    {
        double dpi = Math.Max(0.5, monitor.DpiScale);
        double minClimbTop = monitor.WorkArea.Top + (GetScaledHalfHeight(dpi) * 1.6);
        double maxClimbEnd = Math.Max(minClimbTop + 20, monitor.WorkArea.Bottom - (160.0 * dpi));
        _climbRightWall = rightWall;
        FacingRight = rightWall;
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _isSlidingOnSurface = false;

        if (allowDown && _y < monitor.WorkArea.Bottom - (170.0 * dpi) && _random.NextDouble() < 0.5)
        {
            _climbDirection = 1;
            double remaining = Math.Max(40.0 * dpi, monitor.WorkArea.Bottom - _y);
            _climbTargetY = Math.Min(monitor.WorkArea.Bottom, _y + (110.0 * dpi) + (_random.NextDouble() * remaining * 0.55));
        }
        else
        {
            _climbDirection = -1;
            _climbTargetY = minClimbTop + (_random.NextDouble() * Math.Max(20.0, (maxClimbEnd - minClimbTop) * 0.65));
        }

        EnterState(PetState.Climb, forceRestart: true);
    }

    private void StepFallAndBounce(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        if (_isSlidingOnSurface)
        {
            StepSurfaceSlide(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
            return;
        }

        double gravityPx = GravityDipPerSec2 * dpi;
        double maxSpeedPx = MaxFallSpeedDipPerSec * dpi;
        double prevY = _y;

        if (_settings.EnableThrowBounce)
        {
            _vx *= Math.Pow(0.88, dt);
        }
        else
        {
            _vx *= Math.Pow(0.25, dt);
        }

        _vy = Math.Clamp(_vy + (gravityPx * dt), -maxSpeedPx, maxSpeedPx);
        _x += _vx * dt;
        _y += _vy * dt;

        if (_settings.EnableThrowBounce && !(_cursorLeapingToCatch || _cursorGrabInMidAir))
        {
            _rotationRad = WrapAngleRadians(_rotationRad + (_angularVelRad * dt));
            _angularVelRad *= Math.Pow(0.75, dt);

            if (Hypot(_vx, _vy) < 420.0 * dpi && Math.Abs(_angularVelRad) < 2.2)
            {
                _angularVelRad = 0;
                _rotationRad *= Math.Exp(-dt * 8.0);
                if (Math.Abs(_rotationRad) < 0.015)
                {
                    _rotationRad = 0;
                }
            }
        }
        else
        {
            _rotationRad = 0;
            _angularVelRad = 0;
        }

        double minWallX = monitor.WorkArea.Left + margin;
        double maxWallX = Math.Max(minWallX, monitor.WorkArea.Right - margin);

        if (_x < minWallX || _x > maxWallX)
        {
            bool hitRight = _x > maxWallX;
            double preVx = _vx;
            _x = hitRight ? maxWallX : minWallX;

            if (_settings.EnableThrowBounce)
            {
                if (TryCatchWallFromBounce(hitRight, preVx, _vy, dpi, monitor))
                {
                    return;
                }

                _vx = -preVx * WallBounceRestitution;
                if (Math.Abs(preVx) > 220.0 * dpi)
                {
                    _vx = (hitRight ? -1.0 : 1.0) * Math.Max(Math.Abs(_vx), 160.0 * dpi);
                }

                _vy = (_vy * 0.85) + ((_random.NextDouble() - 0.52) * 300.0 * dpi);
                double impactSpeed = Hypot(preVx, _vy);
                _angularVelRad = (hitRight ? -1.0 : 1.0) * Math.Clamp(impactSpeed / (155.0 * dpi), 3.0, 20.0) * (0.75 + (_random.NextDouble() * 0.5));
                FacingRight = _vx > 0;
                _bounceCountThisFall++;
                TryTriggerImpactReaction(impactSpeed, dpi);
            }
            else
            {
                _vx = 0;
            }
        }
        else if (_settings.EnableThrowBounce && _justWallHoppedCooldown <= 0 && _bounceCountThisFall >= 1 &&
                 _y < monitor.WorkArea.Bottom - (60.0 * dpi) && CanStartWallClimb())
        {
            bool nearLeft = Math.Abs(_x - minWallX) <= 10.0 * dpi;
            bool nearRight = Math.Abs(_x - maxWallX) <= 10.0 * dpi;
            if ((nearLeft || nearRight) && Hypot(_vx, _vy) < WallCatchMaxSpeedDipPerSec * dpi)
            {
                StartWallClimb(nearRight, monitor, allowDown: true);
                return;
            }
        }

        double minCeilingY = monitor.WorkArea.Top + Math.Max(36.0 * dpi, _manifest.FrameHeight * _settings.Scale * dpi * _manifest.Anchor.Y * 0.85);
        if (_y < minCeilingY && _vy < 0)
        {
            _y = minCeilingY;
            if (_settings.EnableThrowBounce)
            {
                double impactVy = Math.Abs(_vy);
                _vy = impactVy * CeilingBounceRestitution;
                _vx += (_random.NextDouble() - 0.5) * Math.Min(480.0 * dpi, impactVy * 0.45);
                _angularVelRad += (_random.NextDouble() - 0.5) * 9.0;
                _bounceCountThisFall++;
                TryTriggerImpactReaction(impactVy, dpi);
            }
            else
            {
                _vy = 0;
            }
        }

        double landingY = 0;
        WindowPlatformInfo landedWin = default;
        bool hitWindow = _vy > 0 && _settings.PerchOnWindows && (windowPlatforms is not null || windowInfos is not null) &&
                         TryFindLandingWindow(prevY, _y, _x, margin, monitor, windowPlatforms, windowInfos, out landingY, out landedWin);
        if (hitWindow || _y >= monitor.WorkArea.Bottom)
        {
            double surfaceY = hitWindow ? landingY : monitor.WorkArea.Bottom;
            double impactVy = _vy;
            _y = surfaceY;

            if (!_cursorLeapingToCatch && !_cursorGrabInMidAir && _settings.EnableThrowBounce && impactVy > MinVerticalBounceDipPerSec * dpi)
            {
                _vy = -impactVy * FloorBounceRestitution;
                _vx *= 0.82;
                _angularVelRad = impactVy >= 650.0 * dpi
                    ? (Math.Abs(_vx) > 120.0 * dpi ? (_vx / (140.0 * dpi)) : (_random.NextDouble() < 0.5 ? -4.5 : 4.5))
                    : 0;
                _bounceCountThisFall++;
                TryTriggerImpactReaction(impactVy, dpi);
            }
            else if (!_cursorLeapingToCatch && !_cursorGrabInMidAir && _settings.EnableThrowBounce && Math.Abs(_vx) > 120.0 * dpi)
            {
                _vy = 0;
                _angularVelRad = 0;
                _isSlidingOnSurface = true;
            }
            else
            {
                FinishLanding(hitWindow ? landedWin : null);
            }
        }
    }

    private void StepSurfaceSlide(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        double frictionStep = GroundFrictionDipPerSec2 * dpi * dt;
        if (Math.Abs(_vx) <= frictionStep)
        {
            _vx = 0;
        }
        else
        {
            _vx -= Math.Sign(_vx) * frictionStep;
        }

        _x += _vx * dt;
        _rotationRad = WrapAngleRadians(_rotationRad) * Math.Exp(-dt * 16.0);
        if (Math.Abs(_rotationRad) < 0.015)
        {
            _rotationRad = 0;
        }

        double minWallX = monitor.WorkArea.Left + margin;
        double maxWallX = Math.Max(minWallX, monitor.WorkArea.Right - margin);
        if (_x < minWallX || _x > maxWallX)
        {
            bool hitRight = _x > maxWallX;
            _x = hitRight ? maxWallX : minWallX;
            if (Math.Abs(_vx) > 180.0 * dpi)
            {
                _vx = -_vx * 0.62;
                FacingRight = _vx > 0;
            }
            else
            {
                _vx = 0;
            }
        }

        // Check if we slid off a floating window top back into mid-air.
        WindowPlatformInfo? currentWin = null;
        if (_y < monitor.WorkArea.Bottom - 4)
        {
            currentWin = FindSupportedWindowPlatform(_x, _y, margin, windowPlatforms, windowInfos);
            if (currentWin is null)
            {
                _isSlidingOnSurface = false;
                return;
            }
        }

        if (Math.Abs(_vx) <= 35.0 * dpi)
        {
            FinishLanding(currentWin);
        }
    }

    private bool TryCatchWallFromBounce(bool rightWall, double preVx, double vy, double dpi, MonitorDescriptor monitor)
    {
        if (_cursorLeapingToCatch || _cursorGrabInMidAir || _justWallHoppedCooldown > 0 || !CanStartWallClimb())
        {
            return false;
        }

        if (_y >= monitor.WorkArea.Bottom - (60.0 * dpi))
        {
            return false;
        }

        double postSpeed = Hypot(preVx * WallBounceRestitution, vy);
        if (postSpeed < WallCatchMaxSpeedDipPerSec * dpi)
        {
            StartWallClimb(rightWall, monitor, allowDown: true);
            return true;
        }

        return false;
    }

    private void FinishLanding(WindowPlatformInfo? windowInfo = null)
    {
        bool hardImpact = _bounceCountThisFall >= 2;
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _isSlidingOnSurface = false;
        _bounceCountThisFall = 0;

        if (hardImpact && _manifest.Animations.ContainsKey("surprised"))
        {
            EnterState(PetState.Surprised, forceRestart: true);
        }
        else
        {
            EnterState(PetState.Idle);
        }

        if (windowInfo is WindowPlatformInfo w && w.Handle != nint.Zero)
        {
            AttachToWindow(w);
        }

        PositionCommitted?.Invoke(_x, _y);
    }

    private void AttachToWindow(WindowPlatformInfo win)
    {
        _attachedWindowHwnd = win.Handle;
        _attachedWindowBounds = win.Bounds;
        _winShakeReversals = 0;
        _winShakeLastDir = 0;
        _winShakeResetTimer = 0;
    }

    private void UpdateAttachedWindowRider(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        WindowPlatformInfo? attachedWindowState)
    {
        if (_attachedWindowHwnd == nint.Zero)
        {
            return;
        }

        if (!_settings.PerchOnWindows ||
            _settings.MovementMode != MovementMode.FreeRoam ||
            _y >= monitor.WorkArea.Bottom - 4 ||
            State is PetState.Drag or PetState.Fall or PetState.Climb)
        {
            _attachedWindowHwnd = nint.Zero;
            return;
        }

        WindowPlatformInfo? live = null;
        if (attachedWindowState is WindowPlatformInfo explicitState)
        {
            if (explicitState.Handle != _attachedWindowHwnd)
            {
                // Window disappeared, minimized, or maximized.
                _attachedWindowHwnd = nint.Zero;
                return;
            }
            live = explicitState;
        }
        else if (windowInfos is not null)
        {
            foreach (WindowPlatformInfo w in windowInfos)
            {
                if (w.Handle == _attachedWindowHwnd)
                {
                    live = w;
                    break;
                }
            }

            if (live is null)
            {
                _attachedWindowHwnd = nint.Zero;
                return;
            }
        }
        else
        {
            return;
        }

        ScreenRect newRect = live.Value.Bounds;
        double winDx = newRect.Left - _attachedWindowBounds.Left;
        double winDy = newRect.Top - _attachedWindowBounds.Top;
        _attachedWindowBounds = newRect;

        if (Math.Abs(winDx) < 0.01 && Math.Abs(winDy) < 0.01)
        {
            return;
        }

        IsRidingMovingWindow = true;
        _x += winDx;
        _y = newRect.Top;
        if (State == PetState.Walk)
        {
            _walkTargetX += winDx;
        }

        double minWinX = newRect.Left + margin;
        double maxWinX = Math.Max(minWinX, newRect.Right - margin);
        _x = Math.Clamp(_x, minWinX, maxWinX);
        ClampHorizontal(monitor);

        if (dt > 0.002 && _settings.EnableGravity && _settings.EnableThrowBounce)
        {
            double winVx = winDx / dt;
            double winVy = winDy / dt;
            double absVx = Math.Abs(winVx);

            if (absVx >= 650.0 * dpi)
            {
                int dir = Math.Sign(winVx);
                if (_winShakeLastDir != 0 && dir != _winShakeLastDir)
                {
                    _winShakeReversals++;
                }
                _winShakeLastDir = dir;
                _winShakeResetTimer = 0.42;
            }

            bool violentVerticalSnap = Math.Abs(winVy) >= 1150.0 * dpi;
            if (_winShakeReversals >= 2 || violentVerticalSnap)
            {
                _winReattachIgnoreHwnd = _attachedWindowHwnd;
                _winReattachCooldown = 0.55;
                _attachedWindowHwnd = nint.Zero;
                _winShakeReversals = 0;
                _winShakeLastDir = 0;

                _vx = (winVx * 0.72) + ((_random.NextDouble() - 0.5) * 380.0 * dpi);
                _vy = -Math.Clamp(440.0 * dpi + (absVx * 0.35), 440.0 * dpi, 1150.0 * dpi);
                _angularVelRad = Math.Sign(Math.Abs(_vx) > 20 ? _vx : 1) * Math.Clamp(Math.Abs(_vx) / (145.0 * dpi), 5.0, 19.0);
                EnterState(PetState.Fall, forceRestart: true);
                InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Drag));
            }
        }
    }

    private bool TryHandleFastCursorDodge(
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor)
    {
        if (!_settings.EnableCursorPlay ||
            _settings.MovementMode != MovementMode.FreeRoam ||
            _cursorDodgeCooldown > 0 ||
            _chasingCursor ||
            _cursorLeapingToCatch ||
            _cursorGrabActive ||
            cursor is not { IsValid: true } c)
        {
            return false;
        }

        if (State is not (PetState.Idle or PetState.Sit or PetState.Walk or PetState.Action))
        {
            return false;
        }

        if (c.SpeedPxPerSec < 1650.0 * dpi)
        {
            return false;
        }

        double spriteTop = _y - (_manifest.FrameHeight * _settings.Scale * dpi * _manifest.Anchor.Y);
        double proximityX = Math.Max(42.0 * dpi, margin * 1.45);
        if (Math.Abs(c.X - _x) > proximityX || c.Y > _y + (12.0 * dpi) || c.Y < spriteTop)
        {
            return false;
        }

        _cursorDodgeCooldown = 4.5;
        double awayDir = c.X <= _x ? 1.0 : -1.0;

        (double surfLeft, double surfRight, _) = ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
        double minX = surfLeft + margin;
        double maxX = Math.Max(minX, surfRight - margin);
        if ((awayDir < 0 && _x - (75.0 * dpi) < minX) || (awayDir > 0 && _x + (75.0 * dpi) > maxX))
        {
            awayDir = -awayDir;
        }

        FacingRight = awayDir < 0;

        if (_settings.EnableGravity)
        {
            _vx = awayDir * 420.0 * dpi;
            _vy = -280.0 * dpi;
            _angularVelRad = awayDir * 2.4;
            EnterState(PetState.Fall, forceRestart: true);
        }
        else
        {
            _x = Math.Clamp(_x + (awayDir * 68.0 * dpi), minX, maxX);
            EnterState(PetState.Surprised, forceRestart: true);
        }

        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Click));
        return true;
    }

    private void TryTriggerImpactReaction(double impactSpeedPxPerSec, double dpi)
    {
        if (impactSpeedPxPerSec > 1050.0 * dpi && _impactDialogueCooldown <= 0)
        {
            _impactDialogueCooldown = 2.8;
            InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Drag));
        }
    }

    private void RecordDragSample(double x, double y, double timeSec)
    {
        _dragSamples[_dragSampleHead] = (x, y, timeSec);
        _dragSampleHead = (_dragSampleHead + 1) % _dragSamples.Length;
        if (_dragSampleCount < _dragSamples.Length)
        {
            _dragSampleCount++;
        }
    }

    private (double Vx, double Vy) ComputeThrowVelocity(double dpi)
    {
        // Require at least two UpdateDrag samples beyond StartDrag so single-step jumps do not slingshot unintentionally.
        if (_dragSampleCount < 3)
        {
            return (0, 0);
        }

        int newestIdx = (_dragSampleHead - 1 + _dragSamples.Length) % _dragSamples.Length;
        (double x1, double y1, double t1) = _dragSamples[newestIdx];

        int anchorIdx = newestIdx;
        double peakVx = 0;
        double peakVy = 0;
        double bestSegSpeed = 0;

        for (int offset = 1; offset < _dragSampleCount - 1; offset++)
        {
            int idx = (_dragSampleHead - 1 - offset + (_dragSamples.Length * 2)) % _dragSamples.Length;
            int prevIdx = (_dragSampleHead - offset + (_dragSamples.Length * 2)) % _dragSamples.Length;
            (double px, double py, double pt) = _dragSamples[idx];
            (double nx, double ny, double nt) = _dragSamples[prevIdx];

            double segDt = nt - pt;
            if (t1 - pt <= DragSampleWindowSeconds && segDt >= 0.002)
            {
                double svx = (nx - px) / segDt;
                double svy = (ny - py) / segDt;
                double segSpeed = Hypot(svx, svy);
                if (segSpeed > bestSegSpeed)
                {
                    bestSegSpeed = segSpeed;
                    peakVx = svx;
                    peakVy = svy;
                }
            }

            if (t1 - pt <= DragSampleWindowSeconds)
            {
                anchorIdx = idx;
            }
            else
            {
                break;
            }
        }

        (double x0, double y0, double t0) = _dragSamples[anchorIdx];
        double windowDt = t1 - t0;
        double avgVx = windowDt >= 0.003 ? (x1 - x0) / windowDt : _vx;
        double avgVy = windowDt >= 0.003 ? (y1 - y0) / windowDt : _vy;

        double maxCap = MaxThrowSpeedDipPerSec * dpi;
        double vx = (avgVx * 0.55) + (peakVx * 0.45);
        double vy = (avgVy * 0.55) + (peakVy * 0.45);

        double mag = Hypot(vx, vy);
        if (mag > maxCap && mag > 0.001)
        {
            double scale = maxCap / mag;
            vx *= scale;
            vy *= scale;
        }

        return (vx, vy);
    }

    private static double Hypot(double x, double y) => Math.Sqrt((x * x) + (y * y));

    private static double WrapAngleRadians(double angle)
    {
        while (angle > Math.PI) angle -= Math.Tau;
        while (angle < -Math.PI) angle += Math.Tau;
        return angle;
    }

    private (double Left, double Right, bool IsTaskbar) ResolveSurfaceHorizontalBounds(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        if (_y < monitor.WorkArea.Bottom - 6 && _settings.PerchOnWindows)
        {
            double margin = GetScaledHalfWidth(monitor.DpiScale);
            if (_attachedWindowHwnd != nint.Zero &&
                Math.Abs(_y - _attachedWindowBounds.Top) <= 6.0 &&
                _x >= _attachedWindowBounds.Left + margin - 6 &&
                _x <= _attachedWindowBounds.Right - margin + 6)
            {
                return (_attachedWindowBounds.Left, _attachedWindowBounds.Right, false);
            }

            WindowPlatformInfo? found = FindSupportedWindowPlatform(_x, _y, margin, windowPlatforms, windowInfos);
            if (found is WindowPlatformInfo w)
            {
                return (w.Bounds.Left, w.Bounds.Right, false);
            }
        }

        return (monitor.WorkArea.Left, monitor.WorkArea.Right, true);
    }

    private WindowPlatformInfo? FindSupportedWindowPlatform(
        double x,
        double y,
        double margin,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        if (!_settings.PerchOnWindows)
        {
            return null;
        }

        if (_attachedWindowHwnd != nint.Zero &&
            Math.Abs(y - _attachedWindowBounds.Top) <= 6.0 &&
            x >= _attachedWindowBounds.Left + margin - 6 &&
            x <= _attachedWindowBounds.Right - margin + 6)
        {
            return new WindowPlatformInfo(_attachedWindowHwnd, _attachedWindowBounds);
        }

        if (windowInfos is not null)
        {
            foreach (WindowPlatformInfo info in windowInfos)
            {
                if (info.Handle != nint.Zero && info.Handle == _winReattachIgnoreHwnd && _winReattachCooldown > 0)
                {
                    continue;
                }

                ScreenRect plat = info.Bounds;
                if (Math.Abs(y - plat.Top) <= 6.0 && x >= plat.Left + margin - 6 && x <= plat.Right - margin + 6)
                {
                    return info;
                }
            }

            return null;
        }

        if (windowPlatforms is not null)
        {
            foreach (ScreenRect plat in windowPlatforms)
            {
                if (Math.Abs(y - plat.Top) <= 6.0 && x >= plat.Left + margin - 6 && x <= plat.Right - margin + 6)
                {
                    return new WindowPlatformInfo(nint.Zero, plat);
                }
            }
        }

        return null;
    }

    private bool TryFindLandingWindow(
        double prevY,
        double newY,
        double x,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        out double landingY,
        out WindowPlatformInfo matchedInfo)
    {
        if (windowInfos is not null)
        {
            foreach (WindowPlatformInfo info in windowInfos)
            {
                if (info.Handle != nint.Zero && info.Handle == _winReattachIgnoreHwnd && _winReattachCooldown > 0)
                {
                    continue;
                }

                ScreenRect plat = info.Bounds;
                if (plat.Top < monitor.WorkArea.Top + 40 || plat.Top >= monitor.WorkArea.Bottom - 20 || plat.Width < margin * 2.5)
                {
                    continue;
                }

                if (x >= plat.Left + margin && x <= plat.Right - margin && prevY <= plat.Top + 6.0 && newY >= plat.Top)
                {
                    landingY = plat.Top;
                    matchedInfo = info;
                    return true;
                }
            }

            landingY = 0;
            matchedInfo = default;
            return false;
        }

        if (windowPlatforms is not null)
        {
            foreach (ScreenRect plat in windowPlatforms)
            {
                if (plat.Top < monitor.WorkArea.Top + 40 || plat.Top >= monitor.WorkArea.Bottom - 20 || plat.Width < margin * 2.5)
                {
                    continue;
                }

                if (x >= plat.Left + margin && x <= plat.Right - margin && prevY <= plat.Top + 6.0 && newY >= plat.Top)
                {
                    landingY = plat.Top;
                    matchedInfo = new WindowPlatformInfo(nint.Zero, plat);
                    return true;
                }
            }
        }

        landingY = 0;
        matchedInfo = default;
        return false;
    }

    private void EnsureOnSurfaceIfGravity(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        if (_settings.MovementMode != MovementMode.FreeRoam || !_settings.EnableGravity)
        {
            return;
        }

        if (_y >= monitor.WorkArea.Bottom - 2)
        {
            _attachedWindowHwnd = nint.Zero;
            return;
        }

        if (_settings.PerchOnWindows)
        {
            double margin = GetScaledHalfWidth(monitor.DpiScale);
            WindowPlatformInfo? found = FindSupportedWindowPlatform(_x, _y, margin, windowPlatforms, windowInfos);
            if (found is WindowPlatformInfo w)
            {
                if (_attachedWindowHwnd == nint.Zero && w.Handle != nint.Zero)
                {
                    AttachToWindow(w);
                }
                return;
            }
        }

        _attachedWindowHwnd = nint.Zero;
        EnterState(PetState.Fall);
    }

    private void ClampHorizontal(MonitorDescriptor monitor)
    {
        double halfW = GetScaledHalfWidth(monitor.DpiScale);
        double minX = monitor.WorkArea.Left + halfW;
        double maxX = Math.Max(minX, monitor.WorkArea.Right - halfW);
        _x = Math.Clamp(_x, minX, maxX);
    }

    private double GetScaledHalfWidth(double dpiScale) => _manifest.FrameWidth * _settings.Scale * dpiScale * 0.35;

    private double GetScaledHalfHeight(double dpiScale) => _manifest.FrameHeight * _settings.Scale * dpiScale * 0.5;

    private void UpdateAudioBeatVibe(double dt, double dpi, double rawPeak)
    {
        double peak = Math.Clamp(double.IsFinite(rawPeak) ? rawPeak : 0.0, 0.0, 1.0);
        bool vibeEligible = _settings.EnableAudioVibe && State is PetState.Idle or PetState.Sit or PetState.Happy;

        if (!_settings.EnableAudioVibe)
        {
            _audioAvgEnergy = 0;
            _audioSmoothEnergy = 0;
            _audioBeatImpulse = 0;
            _audioBeatCooldown = 0;
            _audioVisualLiftPx = 0;
            _audioVisualTiltRad = 0;
            IsAudioVibing = false;
            return;
        }

        if (_audioBeatCooldown > 0)
        {
            _audioBeatCooldown = Math.Max(0.0, _audioBeatCooldown - dt);
        }

        if (!vibeEligible)
        {
            _audioBeatImpulse = Math.Max(0.0, _audioBeatImpulse - (dt * 6.5));
            double decay = Math.Exp(-dt * 18.0);
            _audioVisualLiftPx = _audioVisualLiftPx * decay < 0.05 ? 0.0 : _audioVisualLiftPx * decay;
            _audioVisualTiltRad = Math.Abs(_audioVisualTiltRad * decay) < 0.003 ? 0.0 : _audioVisualTiltRad * decay;
            IsAudioVibing = false;
            return;
        }

        double smoothRate = peak > _audioSmoothEnergy ? 18.0 : 5.5;
        _audioSmoothEnergy += (peak - _audioSmoothEnergy) * (1.0 - Math.Exp(-dt * smoothRate));
        _audioAvgEnergy += (peak - _audioAvgEnergy) * (1.0 - Math.Exp(-dt * 2.8));

        if (peak >= 0.075 &&
            peak > (_audioAvgEnergy * 1.24) + 0.03 &&
            _audioBeatCooldown <= 0.0)
        {
            double punch = Math.Clamp((peak - _audioAvgEnergy) * 2.4, 0.55, 1.0);
            _audioBeatImpulse = Math.Max(_audioBeatImpulse, punch);
            _audioBeatSign = -_audioBeatSign;
            _audioBeatCooldown = 0.21;
        }

        _audioBeatImpulse = Math.Max(0.0, _audioBeatImpulse - (dt * 4.2));
        if (_audioSmoothEnergy >= 0.05)
        {
            _audioGroovePhase = (_audioGroovePhase + (dt * 7.8)) % (Math.PI * 2.0);
        }

        double beatBounce = _audioBeatImpulse * (2.0 - _audioBeatImpulse);
        double grooveBounce = _audioSmoothEnergy >= 0.06
            ? Math.Max(0.0, Math.Sin(_audioGroovePhase)) * Math.Clamp(_audioSmoothEnergy, 0.0, 0.45) * 4.2
            : 0.0;
        double liftDip = (beatBounce * 6.5) + grooveBounce;
        double targetLiftPx = Math.Clamp(liftDip * dpi, 0.0, 10.0 * dpi);
        double grooveTilt = _audioSmoothEnergy >= 0.06 ? Math.Sin(_audioGroovePhase * 0.5) * 0.032 : 0.0;
        double targetTiltRad = (_audioBeatSign * 0.095 * _audioBeatImpulse) + grooveTilt;

        double settleFactor = 1.0 - Math.Exp(-dt * 24.0);
        _audioVisualLiftPx += (targetLiftPx - _audioVisualLiftPx) * settleFactor;
        _audioVisualTiltRad += (targetTiltRad - _audioVisualTiltRad) * settleFactor;

        if (_audioVisualLiftPx < 0.08 && targetLiftPx < 0.05)
        {
            _audioVisualLiftPx = 0.0;
        }

        if (Math.Abs(_audioVisualTiltRad) < 0.003 && Math.Abs(targetTiltRad) < 0.002)
        {
            _audioVisualTiltRad = 0.0;
        }

        IsAudioVibing = _audioVisualLiftPx >= 0.20 || Math.Abs(_audioVisualTiltRad) >= 0.005 || _audioSmoothEnergy >= 0.05;
    }

    private bool CanStartCursorGrab(CursorSnapshot? cursor, double dpi, bool allowHighAltitude = false)
    {
        if (!_settings.EnableCursorControl ||
            _settings.ClickThrough ||
            _settings.MovementMode != MovementMode.FreeRoam ||
            _cursorGrabActive ||
            _cursorLeapingToCatch ||
            _cursorGrabCooldown > 0 ||
            cursor is not { IsValid: true } c ||
            c.AnyButtonDown)
        {
            return false;
        }

        if (!_manifest.Animations.ContainsKey("walk") && !_manifest.Animations.ContainsKey("walkLeft"))
        {
            return false;
        }

        double maxHoriz = Math.Max(115.0 * dpi, GetScaledHalfWidth(dpi) * 2.2);
        return (allowHighAltitude || c.Y <= _y + (18.0 * dpi)) && Math.Abs(c.X - _x) <= maxHoriz;
    }

    private void TryStartHoverCursorGrab(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        CursorSnapshot? cursor,
        bool allowCursorControl)
    {
        if (!allowCursorControl ||
            !_settings.EnableCursorControl ||
            _settings.ClickThrough ||
            _settings.MovementMode != MovementMode.FreeRoam ||
            _cursorGrabCooldown > 0 ||
            _chasingCursor ||
            _cursorLeapingToCatch ||
            State is not (PetState.Idle or PetState.Sit or PetState.Happy or PetState.Action) ||
            cursor is not { IsValid: true } c ||
            c.AnyButtonDown ||
            (!_manifest.Animations.ContainsKey("walk") && !_manifest.Animations.ContainsKey("walkLeft")))
        {
            _cursorHoverStillSec = 0;
            _cursorAnywhereStillSec = 0;
            return;
        }

        if (!monitor.WorkArea.Contains((int)Math.Round(c.X), (int)Math.Round(c.Y)))
        {
            _cursorHoverStillSec = 0;
            _cursorAnywhereStillSec = 0;
            return;
        }

        if (c.SpeedPxPerSec > 120.0 * dpi || Hypot(c.X - _cursorStillRefX, c.Y - _cursorStillRefY) > 16.0 * dpi)
        {
            _cursorHoverStillSec = 0;
            _cursorAnywhereStillSec = 0;
            _cursorStillRefX = c.X;
            _cursorStillRefY = c.Y;
            return;
        }

        double spriteTop = _y - (_manifest.FrameHeight * _settings.Scale * dpi * _manifest.Anchor.Y);
        double reachX = Math.Max(110.0 * dpi, margin * 2.1);
        bool inVerticalBodyBand = c.Y >= spriteTop - (75.0 * dpi) && c.Y <= _y + (18.0 * dpi);
        bool inCloseBox = Math.Abs(c.X - _x) <= reachX && inVerticalBodyBand;

        if (inCloseBox)
        {
            _cursorHoverStillSec += dt;
            _cursorAnywhereStillSec += dt;
            if (_cursorHoverStillSec >= 0.60)
            {
                _cursorHoverStillSec = 0;
                _cursorAnywhereStillSec = 0;
                if (Math.Abs(c.X - _x) <= 44.0 * dpi)
                {
                    StartCursorGrab(c, dpi, monitor);
                }
                else
                {
                    StartCursorSprintApproach(c, dpi, margin, monitor);
                }
            }
            return;
        }

        _cursorHoverStillSec = 0;
        _cursorAnywhereStillSec += dt;
        if (_cursorAnywhereStillSec >= 1.35)
        {
            _cursorAnywhereStillSec = 0;
            if (Math.Abs(c.X - _x) <= 44.0 * dpi && c.Y < spriteTop - (65.0 * dpi) && _settings.EnableGravity)
            {
                StartCursorLeap(c, dpi, monitor);
            }
            else
            {
                StartCursorSprintApproach(c, dpi, margin, monitor);
            }
        }
    }

    private void StartCursorSprintApproach(CursorSnapshot c, double dpi, double margin, MonitorDescriptor monitor)
    {
        (double surfLeft, double surfRight, _) = ResolveSurfaceHorizontalBounds(monitor, null, null);
        double minWalkX = surfLeft + margin;
        double maxWalkX = Math.Max(minWalkX, surfRight - margin);
        _walkTargetX = Math.Clamp(c.X, minWalkX, maxWalkX);
        _chasingCursor = true;
        _cursorApproachMode = true;
        _cursorChaseElapsed = 0;
        _cursorChaseCooldown = 7.5;
        FacingRight = _walkTargetX >= _x;
        EnterState(PetState.Walk, forceRestart: true);
    }

    private void StartCursorLeap(CursorSnapshot c, double dpi, MonitorDescriptor monitor)
    {
        double chestY = _y - (_manifest.FrameHeight * _settings.Scale * dpi * 0.45);
        double climbNeeded = Math.Max(60.0 * dpi, chestY - c.Y);
        double gravityPx = GravityDipPerSec2 * dpi;
        double vY = -Math.Clamp(Math.Sqrt(2.0 * gravityPx * (climbNeeded + (55.0 * dpi))), 460.0 * dpi, 1850.0 * dpi);
        double tApex = Math.Abs(vY) / gravityPx;
        double vX = Math.Clamp((c.X - _x) / Math.Max(0.22, tApex), -360.0 * dpi, 360.0 * dpi);

        _attachedWindowHwnd = nint.Zero;
        _vx = vX;
        _vy = vY;
        _rotationRad = 0;
        _angularVelRad = 0;
        _isSlidingOnSurface = false;
        _bounceCountThisFall = 0;
        _cursorLeapingToCatch = true;
        FacingRight = c.X >= _x;
        EnterState(PetState.Fall, forceRestart: true);
    }

    private void TryCatchCursorDuringLeap(double dt, double dpi, MonitorDescriptor monitor, CursorSnapshot? cursor, bool allowCursorControl)
    {
        if (!_cursorLeapingToCatch ||
            !allowCursorControl ||
            !_settings.EnableCursorControl ||
            cursor is not { IsValid: true } c ||
            c.AnyButtonDown ||
            State != PetState.Fall)
        {
            _cursorLeapingToCatch = false;
            return;
        }

        double steerVx = Math.Clamp((c.X - _x) * 3.0, -340.0 * dpi, 340.0 * dpi);
        _vx += (steerVx - _vx) * Math.Min(1.0, dt * 6.0);
        FacingRight = _vx >= 0;

        double chestY = _y - (_manifest.FrameHeight * _settings.Scale * dpi * 0.45);
        bool withinCatchZone = Math.Abs(c.X - _x) <= 68.0 * dpi && Math.Abs(c.Y - chestY) <= 68.0 * dpi;
        bool apexCatch = _vy >= 0 && Math.Abs(c.X - _x) <= 78.0 * dpi && _y < monitor.WorkArea.Bottom - (32.0 * dpi) && c.Y <= _y;

        if (withinCatchZone || apexCatch)
        {
            _cursorLeapingToCatch = false;
            StartCursorGrab(c, dpi, monitor, caughtInMidAir: true);
        }
    }

    private CursorInteractionStyle PickCursorInteractionStyle()
    {
        double roll = _random.NextDouble();
        if (roll < 0.34)
        {
            return CursorInteractionStyle.ThrowArc;
        }

        return roll < 0.67 ? CursorInteractionStyle.ShoveSlide : CursorInteractionStyle.Carry;
    }

    private void StartCursorGrab(
        CursorSnapshot c,
        double dpi,
        MonitorDescriptor monitor,
        bool caughtInMidAir = false,
        CursorInteractionStyle? styleOverride = null)
    {
        CursorInteractionStyle style = styleOverride ?? PickCursorInteractionStyle();
        (double surfLeft, double surfRight, _) = ResolveSurfaceHorizontalBounds(monitor, null, null);
        double margin = GetScaledHalfWidth(dpi);
        double minSafeX = Math.Max(monitor.WorkArea.Left + (72.0 * dpi), surfLeft + margin);
        double maxSafeX = Math.Max(minSafeX, Math.Min(monitor.WorkArea.Right - (72.0 * dpi), surfRight - margin));
        double dir = (_x - minSafeX) <= (maxSafeX - _x) ? 1.0 : -1.0;

        double travelDip = style == CursorInteractionStyle.Carry ? 540.0 : 120.0;
        double targetX = Math.Clamp(_x + (dir * travelDip * dpi), minSafeX, maxSafeX);
        if (Math.Abs(targetX - _x) < 40.0 * dpi)
        {
            dir = -dir;
            targetX = Math.Clamp(_x + (dir * travelDip * dpi), minSafeX, maxSafeX);
        }

        _cursorGrabActive = true;
        ActiveCursorStyle = style;
        _cursorGrabInMidAir = caughtInMidAir;
        _cursorLeapingToCatch = false;
        _cursorLaunchActive = false;
        _cursorLaunchElapsed = 0;
        _cursorGrabElapsed = 0;
        _cursorGrabDuration = style == CursorInteractionStyle.Carry ? 2.45 : 1.75;
        _cursorGrabDirection = dir;
        _cursorGrabTargetX = targetX;
        _cursorGrabStartY = Math.Clamp(c.Y, monitor.WorkArea.Top + (24.0 * dpi), monitor.WorkArea.Bottom - (24.0 * dpi));
        _cursorGrabLatchOffsetX = Math.Clamp(c.X - _x, -44.0 * dpi, 44.0 * dpi);
        DesiredCursorPosition = (
            Math.Clamp(c.X, monitor.WorkArea.Left + (24.0 * dpi), monitor.WorkArea.Right - (24.0 * dpi)),
            _cursorGrabStartY);
        _walkTargetX = targetX;
        FacingRight = dir > 0;

        if (caughtInMidAir)
        {
            _vx = Math.Clamp(_vx * 0.4, -120.0 * dpi, 120.0 * dpi);
            _rotationRad = 0;
            _angularVelRad = 0;
            State = PetState.Fall;
        }
        else
        {
            EnterState(PetState.Walk, forceRestart: true);
            _animation.SetClip(_manifest, StateToClipKey(PetState.Walk), "walk");
        }

        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Click));
    }

    private bool StepActiveCursorGrab(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor,
        bool allowCursorControl)
    {
        if (cursor is not { IsValid: true } c ||
            c.AnyButtonDown ||
            !allowCursorControl ||
            !_settings.EnableCursorControl ||
            _settings.ClickThrough ||
            _settings.MovementMode != MovementMode.FreeRoam ||
            State is PetState.Drag or PetState.Climb ||
            (!_cursorGrabInMidAir && !_cursorLaunchActive && State == PetState.Fall))
        {
            CancelCursorGrab(cooldownSec: 5.0);
            return false;
        }

        // Alan-Becker shake-off: if user physically moves or flicks mouse away, instant release & recoil!
        if (c.UserExternalDeltaPx > 8.5 * dpi)
        {
            bool wasInFlight = _cursorLaunchActive;
            double awayDir = c.X >= _x ? -1.0 : 1.0;
            CancelCursorGrab(cooldownSec: 14.0);
            FacingRight = awayDir < 0;
            if (!wasInFlight && _settings.EnableGravity)
            {
                _vx = awayDir * 360.0 * dpi;
                _vy = -250.0 * dpi;
                _angularVelRad = awayDir * 4.5;
                EnterState(PetState.Fall, forceRestart: true);
            }
            else
            {
                EnterState(PetState.Surprised, forceRestart: true);
            }

            InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Click));
            return true;
        }

        if (_cursorLaunchActive)
        {
            StepCursorLaunchPhysics(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
            return true;
        }

        if (_cursorGrabInMidAir)
        {
            StepFallAndBounce(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
            if (State != PetState.Fall)
            {
                _cursorGrabInMidAir = false;
                _cursorGrabElapsed = 0;
                (double landLeft, double landRight, _) = ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
                double landMinX = landLeft + margin;
                double landMaxX = Math.Max(landMinX, landRight - margin);
                double dir = (_x - landMinX) <= (landMaxX - _x) ? 1.0 : -1.0;
                double travelDip = ActiveCursorStyle == CursorInteractionStyle.Carry ? 540.0 : 120.0;
                _cursorGrabDirection = dir;
                _cursorGrabTargetX = Math.Clamp(_x + (dir * travelDip * dpi), landMinX, landMaxX);
                _cursorGrabStartY = DesiredCursorPosition?.Y ?? c.Y;
                _cursorGrabLatchOffsetX = Math.Clamp((DesiredCursorPosition?.X ?? c.X) - _x, -44.0 * dpi, 44.0 * dpi);
                FacingRight = dir > 0;
                EnterState(PetState.Walk, forceRestart: true);
                _animation.SetClip(_manifest, StateToClipKey(PetState.Walk), "walk");
            }
            else
            {
                double airChestY = _y - (_manifest.FrameHeight * _settings.Scale * dpi * 0.45);
                double airSafeX = Math.Clamp(_x + (_cursorGrabDirection * 18.0 * dpi), monitor.WorkArea.Left + (24.0 * dpi), monitor.WorkArea.Right - (24.0 * dpi));
                double airSafeY = Math.Clamp(airChestY, monitor.WorkArea.Top + (24.0 * dpi), monitor.WorkArea.Bottom - (24.0 * dpi));
                DesiredCursorPosition = (airSafeX, airSafeY);
            }

            return true;
        }

        _cursorGrabElapsed += dt;

        (double surfLeft, double surfRight, _) = ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
        double minWalkX = surfLeft + margin;
        double maxWalkX = Math.Max(minWalkX, surfRight - margin);
        double clampedTarget = Math.Clamp(_cursorGrabTargetX, minWalkX, maxWalkX);

        double speedPx = (ActiveCursorStyle == CursorInteractionStyle.Carry ? 2.15 : 2.60) * _settings.WalkSpeedDipPerSec * dpi;
        double diff = clampedTarget - _x;
        double stepDist = speedPx * dt;

        if (Math.Abs(diff) <= Math.Max(4.0, stepDist) || _cursorGrabElapsed >= _cursorGrabDuration)
        {
            if (Math.Abs(diff) <= Math.Max(4.0, stepDist))
            {
                _x = clampedTarget;
            }

            if (ActiveCursorStyle != CursorInteractionStyle.Carry)
            {
                double chestFallbackY = _y - (_manifest.FrameHeight * _settings.Scale * dpi * 0.45);
                double launchX = Math.Clamp(_x + (_cursorGrabDirection * Math.Max(22.0 * dpi, margin * 0.62)), monitor.WorkArea.Left + (24.0 * dpi), monitor.WorkArea.Right - (24.0 * dpi));
                double launchY = Math.Clamp(chestFallbackY, monitor.WorkArea.Top + (24.0 * dpi), monitor.WorkArea.Bottom - (24.0 * dpi));
                BeginCursorLaunch(dpi, monitor, launchX, launchY);
                return true;
            }

            _vx = 0;
            CancelCursorGrab(cooldownSec: 7.0);
            PetState finishState = HasSpecialClips && _random.NextDouble() < 0.45 ? PetState.Action : PetState.Happy;
            EnterState(finishState, forceRestart: true);
            return true;
        }

        FacingRight = diff > 0;
        _animation.SetClip(_manifest, StateToClipKey(PetState.Walk), "walk");
        _vx = FacingRight ? speedPx : -speedPx;
        _x = Math.Clamp(_x + (_vx * dt), minWalkX, maxWalkX);
        EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);

        if (!_cursorGrabActive)
        {
            return true;
        }

        if (State == PetState.Fall)
        {
            _cursorGrabInMidAir = true;
            return true;
        }

        double targetLeadOffset = _cursorGrabDirection * Math.Max(22.0 * dpi, margin * 0.62);
        double blendX = Math.Clamp(_cursorGrabElapsed / 0.16, 0.0, 1.0);
        double smoothOffsetX = _cursorGrabLatchOffsetX + ((targetLeadOffset - _cursorGrabLatchOffsetX) * blendX);

        double chestY = _y - (_manifest.FrameHeight * _settings.Scale * dpi * 0.45);
        double blendY = Math.Clamp(_cursorGrabElapsed / 0.18, 0.0, 1.0);
        double grabY = _cursorGrabStartY + ((chestY - _cursorGrabStartY) * blendY);

        double safeCurX = Math.Clamp(_x + smoothOffsetX, monitor.WorkArea.Left + (24.0 * dpi), monitor.WorkArea.Right - (24.0 * dpi));
        double safeCurY = Math.Clamp(grabY, monitor.WorkArea.Top + (24.0 * dpi), monitor.WorkArea.Bottom - (24.0 * dpi));

        if (ActiveCursorStyle != CursorInteractionStyle.Carry && _cursorGrabElapsed >= 0.28)
        {
            BeginCursorLaunch(dpi, monitor, safeCurX, safeCurY);
            return true;
        }

        DesiredCursorPosition = (safeCurX, safeCurY);
        return true;
    }

    private void BeginCursorLaunch(double dpi, MonitorDescriptor monitor, double launchX, double launchY)
    {
        double pad = 24.0 * dpi;
        double minX = monitor.WorkArea.Left + pad;
        double maxX = Math.Max(minX, monitor.WorkArea.Right - pad);
        double minY = monitor.WorkArea.Top + pad;
        double maxY = Math.Max(minY, monitor.WorkArea.Bottom - pad);

        _cursorLaunchActive = true;
        _cursorLaunchElapsed = 0;
        _cursorLaunchX = Math.Clamp(launchX, minX, maxX);
        _cursorLaunchY = Math.Clamp(launchY, minY, maxY);

        if (ActiveCursorStyle == CursorInteractionStyle.ThrowArc)
        {
            _cursorVx = _cursorGrabDirection * 1260.0 * dpi;
            _cursorVy = -780.0 * dpi;
            _cursorLaunchDuration = 1.35;
        }
        else
        {
            _cursorVx = _cursorGrabDirection * 1140.0 * dpi;
            _cursorVy = 0;
            _cursorLaunchDuration = 1.05;
        }

        _vx = 0;
        FacingRight = _cursorGrabDirection > 0;
        PetState watchState = ActiveCursorStyle == CursorInteractionStyle.ThrowArc && HasSpecialClips
            ? PetState.Action
            : (HasSpecialClips && _random.NextDouble() < 0.40 ? PetState.Action : PetState.Happy);
        EnterState(watchState, forceRestart: true);
        DesiredCursorPosition = (_cursorLaunchX, _cursorLaunchY);
    }

    private void StepCursorLaunchPhysics(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        _cursorLaunchElapsed += dt;
        EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
        if (State == PetState.Fall)
        {
            StepFallAndBounce(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
        }

        double pad = 24.0 * dpi;
        double minX = monitor.WorkArea.Left + pad;
        double maxX = Math.Max(minX, monitor.WorkArea.Right - pad);
        double minY = monitor.WorkArea.Top + pad;
        double maxY = Math.Max(minY, monitor.WorkArea.Bottom - pad);

        if (ActiveCursorStyle == CursorInteractionStyle.ThrowArc)
        {
            _cursorVy += 1600.0 * dpi * dt;
            _cursorVx *= Math.Exp(-0.45 * dt);
            _cursorLaunchX += _cursorVx * dt;
            _cursorLaunchY += _cursorVy * dt;

            if (_cursorLaunchX < minX)
            {
                _cursorLaunchX = minX;
                _cursorVx = Math.Abs(_cursorVx) * 0.72;
            }
            else if (_cursorLaunchX > maxX)
            {
                _cursorLaunchX = maxX;
                _cursorVx = -Math.Abs(_cursorVx) * 0.72;
            }

            if (_cursorLaunchY < minY)
            {
                _cursorLaunchY = minY;
                _cursorVy = Math.Abs(_cursorVy) * 0.65;
            }
            else if (_cursorLaunchY > maxY)
            {
                _cursorLaunchY = maxY;
                _cursorVy = -Math.Abs(_cursorVy) * 0.60;
                _cursorVx *= 0.82;
            }
        }
        else
        {
            // ShoveSlide: crisp floor/air horizontal glide with smooth friction + wall rebound.
            _cursorVx *= Math.Exp(-2.25 * dt);
            _cursorLaunchX += _cursorVx * dt;
            if (_cursorLaunchX < minX)
            {
                _cursorLaunchX = minX;
                _cursorVx = Math.Abs(_cursorVx) * 0.58;
            }
            else if (_cursorLaunchX > maxX)
            {
                _cursorLaunchX = maxX;
                _cursorVx = -Math.Abs(_cursorVx) * 0.58;
            }
        }

        DesiredCursorPosition = (Math.Clamp(_cursorLaunchX, minX, maxX), Math.Clamp(_cursorLaunchY, minY, maxY));
        FacingRight = _cursorLaunchX >= _x;

        bool settledSlide = ActiveCursorStyle == CursorInteractionStyle.ShoveSlide &&
                            _cursorLaunchElapsed >= 0.35 &&
                            Math.Abs(_cursorVx) <= 28.0 * dpi;

        if (settledSlide || _cursorLaunchElapsed >= _cursorLaunchDuration)
        {
            CancelCursorGrab(cooldownSec: 7.0);
            if (State != PetState.Fall)
            {
                EnterState(PetState.Idle);
            }
        }
    }

    private void CancelCursorGrab(double cooldownSec)
    {
        _cursorGrabActive = false;
        ActiveCursorStyle = CursorInteractionStyle.None;
        _cursorGrabInMidAir = false;
        _cursorLeapingToCatch = false;
        _cursorLaunchActive = false;
        _cursorLaunchElapsed = 0;
        _cursorGrabElapsed = 0;
        _cursorHoverStillSec = 0;
        _cursorAnywhereStillSec = 0;
        DesiredCursorPosition = null;
        if (cooldownSec > _cursorGrabCooldown)
        {
            _cursorGrabCooldown = cooldownSec;
        }
    }
}
