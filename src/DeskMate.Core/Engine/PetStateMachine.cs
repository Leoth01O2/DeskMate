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
public sealed class PetStateMachine : IPetMotionHost
{
    private const double MaxDeltaSeconds = 0.10;
    private const double GravityDipPerSec2 = 1750.0;
    private const double MaxFallSpeedDipPerSec = 4200.0;
    private const double MaxThrowSpeedDipPerSec = 4200.0;
    private const double WallBounceRestitution = 0.74;
    private const double CeilingBounceRestitution = 0.64;
    private const double FloorBounceRestitution = 0.50;
    private const double MinVerticalBounceDipPerSec = 310.0;
    private const double GroundFrictionDipPerSec2 = 1150.0;
    private const double WallCatchMaxSpeedDipPerSec = 380.0;
    private const double PettingWindowSeconds = 0.85;

    private readonly IRandomSource _random;
    private readonly AnimationPlayer _animation = new();
    private readonly DragVelocityEstimator _dragVelocity = new();
    private readonly WindowSurfaceTracker _windowSurface = new();
    private readonly AudioBeatVibeTracker _audioVibe = new();
    private readonly SpringSquashTracker _squashSpring = new();
    private readonly CursorPlayController _cursorPlay;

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
    private bool _climbRightWall;
    private int _climbDirection = -1;
    private double _climbTargetY;

    // Hover-petting oscillation state.
    private bool _hasHoverBaseline;
    private double _lastHoverX;
    private double _lastHoverDelta;
    private int _hoverReversals;
    private double _hoverResetTimer;
    private double _pettingCooldown;
    private string? _lastSpecialClipKey;
    private bool _sleepEntering;
    private bool _wakingUp;
    private bool _showingLoading;

    /// <summary>Raised when the pet wants to speak or notify the user.</summary>
    public event Action<PetInteractionEvent>? InteractionTriggered;

    /// <summary>Raised when a stable rest/drop position should be saved.</summary>
    public event Action<double, double>? PositionCommitted;

    /// <summary>Current FSM state.</summary>
    public PetState State { get; private set; } = PetState.Idle;

    /// <summary>True when facing right; false when mirrored left.</summary>
    public bool FacingRight { get; private set; } = true;

    /// <summary>Whether the currently active clip permits horizontal mirroring.</summary>
    public bool CurrentClipAllowsFlipX => _animation.AllowFlipX;

    /// <summary>Window handle the pet is currently perched on, or zero if on taskbar/air.</summary>
    public nint AttachedWindowHandle => _windowSurface.AttachedWindowHandle;

    /// <summary>True on ticks where an attached application window moved.</summary>
    public bool IsRidingMovingWindow => _windowSurface.IsRidingMovingWindow;

    /// <summary>True while active audio playback is driving a beat vibe animation.</summary>
    public bool IsAudioVibing => _audioVibe.IsVibing;

    /// <summary>True while damped spring squash-and-stretch motion is still settling.</summary>
    public bool IsSpringActive => _squashSpring.IsActive;

    /// <summary>True while this pet is actively carrying, shoving, or launching the OS mouse cursor.</summary>
    public bool IsControllingCursor => _cursorPlay.IsControllingCursor;

    /// <summary>Active physical cursor interaction mode while <see cref="IsControllingCursor"/> is true.</summary>
    public CursorInteractionStyle ActiveCursorStyle => _cursorPlay.ActiveStyle;

    /// <summary>Desired physical cursor coordinate while active push/tug/launch is underway, or null.</summary>
    public (double X, double Y)? DesiredCursorPosition => _cursorPlay.DesiredCursorPosition;

    /// <summary>Bottom-center X coordinate in physical screen pixels.</summary>
    public double BottomCenterX => _x;

    /// <summary>Bottom-center Y coordinate in physical screen pixels.</summary>
    public double BottomCenterY => _y;

    /// <summary>Current horizontal velocity in physical pixels per second.</summary>
    public double VelocityX => _vx;

    /// <summary>Current vertical velocity in physical pixels per second.</summary>
    public double VelocityY => _vy;

    /// <summary>Whether the active character manifest defines at least one special animation clip.</summary>
    public bool SupportsSpecialClips => _manifest.HasAnySpecialClip();

    /// <summary>Target playback cadence of the current animation clip.</summary>
    public double TargetClipFps => _animation.CurrentFps;

    // Explicit IPetMotionHost surface for CursorPlayController (zero per-tick heap allocations).
    double IPetMotionHost.X { get => _x; set => _x = value; }
    double IPetMotionHost.Y { get => _y; set => _y = value; }
    double IPetMotionHost.Vx { get => _vx; set => _vx = value; }
    double IPetMotionHost.Vy { get => _vy; set => _vy = value; }
    double IPetMotionHost.RotationRad { get => _rotationRad; set => _rotationRad = value; }
    double IPetMotionHost.AngularVelRad { get => _angularVelRad; set => _angularVelRad = value; }
    double IPetMotionHost.WalkTargetX { get => _walkTargetX; set => _walkTargetX = value; }
    bool IPetMotionHost.FacingRight { get => FacingRight; set => FacingRight = value; }
    bool IPetMotionHost.IsSlidingOnSurface { get => _isSlidingOnSurface; set => _isSlidingOnSurface = value; }
    int IPetMotionHost.BounceCountThisFall { get => _bounceCountThisFall; set => _bounceCountThisFall = value; }
    CharacterManifest IPetMotionHost.Manifest => _manifest;
    AppSettings IPetMotionHost.Settings => _settings;
    double IPetMotionHost.GetScaledHalfWidth(double dpi) => GetScaledHalfWidth(dpi);
    void IPetMotionHost.ClearAttachedWindow() => _windowSurface.ClearAttachment();
    (double Left, double Right, bool IsTaskbar) IPetMotionHost.ResolveSurfaceHorizontalBounds(
        MonitorDescriptor monitor, IReadOnlyList<ScreenRect>? windowPlatforms, IReadOnlyList<WindowPlatformInfo>? windowInfos) =>
        ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
    void IPetMotionHost.EnsureOnSurfaceIfGravity(
        MonitorDescriptor monitor, IReadOnlyList<ScreenRect>? windowPlatforms, IReadOnlyList<WindowPlatformInfo>? windowInfos) =>
        EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
    void IPetMotionHost.StepFallAndBounce(
        double dt, double dpi, double margin, MonitorDescriptor monitor, IReadOnlyList<ScreenRect>? windowPlatforms, IReadOnlyList<WindowPlatformInfo>? windowInfos) =>
        StepFallAndBounce(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
    void IPetMotionHost.EnterState(PetState newState, bool forceRestart) => EnterState(newState, forceRestart);
    void IPetMotionHost.SetStateWithoutClipReset(PetState newState) => State = newState;
    void IPetMotionHost.SetWalkClip() => _animation.SetClip(_manifest, StateToClipKey(PetState.Walk), "walk");
    void IPetMotionHost.RaiseInteraction(DialogueCategory category) => InteractionTriggered?.Invoke(new PetInteractionEvent(category));

    /// <summary>Initializes the state machine.</summary>
    public PetStateMachine(CharacterManifest manifest, AppSettings settings, MonitorDescriptor initialMonitor, IRandomSource random)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        ArgumentNullException.ThrowIfNull(initialMonitor);
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _cursorPlay = new CursorPlayController(_random);

        InitializePosition(initialMonitor);
        EnterState(PetState.Idle, forceRestart: true);
    }

    /// <summary>Replaces the active character pack without resetting position.</summary>
    public void SetCharacter(CharacterManifest manifest)
    {
        _manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
        _lastSpecialClipKey = null;
        _sleepEntering = false;
        _wakingUp = false;
        _showingLoading = false;

        bool canWalk = _manifest.Animations.ContainsKey("walk") || _manifest.Animations.ContainsKey("walkLeft");
        if (!canWalk)
        {
            _cursorPlay.CancelGrab(cooldownSec: 1.0);
            if (State == PetState.Walk)
            {
                _vx = 0;
                EnterState(PetState.Idle, forceRestart: true);
                return;
            }
        }

        _animation.SetClip(_manifest, StateToClipKey(State), "idle", forceRestart: true);
    }

    /// <summary>Applies updated user settings.</summary>
    public void ApplySettings(AppSettings settings, MonitorDescriptor currentMonitor)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        ArgumentNullException.ThrowIfNull(currentMonitor);

        if (!_settings.EnableCursorControl || _settings.ClickThrough || _settings.MovementMode == MovementMode.Pinned)
        {
            _cursorPlay.CancelGrab(cooldownSec: 4.0);
        }

        if (_settings.MovementMode == MovementMode.Pinned && State == PetState.Walk)
        {
            EnterState(PetState.Idle);
        }

        EnsureInsideMonitor(currentMonitor);
    }

    /// <summary>Cancels an active cursor push/tug cleanly from host safety checks.</summary>
    public void AbortCursorControl(double cooldownSec = 10.0) => _cursorPlay.CancelGrab(cooldownSec);

    /// <summary>Moves the pet cleanly to the center-bottom of the specified monitor.</summary>
    public void SummonToCenter(MonitorDescriptor monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        _cursorPlay.CancelGrab(cooldownSec: 4.0);
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _windowSurface.ClearAttachment();
        _x = monitor.WorkArea.Left + (monitor.WorkArea.Width * 0.5);
        _y = monitor.WorkArea.Bottom;
        EnsureInsideMonitor(monitor);
        EnterState(PetState.Happy, forceRestart: true);
        PositionCommitted?.Invoke(_x, _y);
    }

    /// <summary>Places a pet cleanly at a chosen coordinate without persisting primary position.</summary>
    public void PlaceAt(double physicalX, double physicalY, bool facingRight, MonitorDescriptor monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        _cursorPlay.CancelGrab(cooldownSec: 0.0);
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _windowSurface.ClearAttachment();
        FacingRight = facingRight;
        _x = PetMotionMath.FiniteOr(physicalX, monitor.WorkArea.Left + (monitor.WorkArea.Width * 0.5));
        _y = PetMotionMath.FiniteOr(physicalY, monitor.WorkArea.Bottom);
        EnsureInsideMonitor(monitor);
        EnterState(PetState.Idle, forceRestart: true);
    }

    /// <summary>Returns approximate collision extents in physical pixels at the given DPI.</summary>
    public (double HalfWidth, double Height) GetCollisionExtents(double dpiScale)
    {
        double dpi = PetMotionMath.SafeDpi(dpiScale);
        return (GetScaledHalfWidth(dpi), _manifest.FrameHeight * _settings.Scale * dpi);
    }

    /// <summary>Applies an elastic collision knockback impulse from another pet in the squad.</summary>
    public void ApplyCompanionKnockback(double impulseVx, double impulseVy, MonitorDescriptor monitor, bool allowLaunchFall, bool emitBubble)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (State == PetState.Drag || !double.IsFinite(impulseVx) || !double.IsFinite(impulseVy))
        {
            return;
        }

        _cursorPlay.CancelGrab(cooldownSec: 6.0);
        _cursorPlay.ClearChase();
        double dpi = PetMotionMath.SafeDpi(monitor.DpiScale);

        if (allowLaunchFall && _settings.MovementMode == MovementMode.FreeRoam && _settings.EnableGravity)
        {
            _windowSurface.ClearAttachment();
            _vx = Math.Clamp(impulseVx, -MaxThrowSpeedDipPerSec, MaxThrowSpeedDipPerSec);
            _vy = PetMotionMath.ClampPreferMax(impulseVy, -MaxThrowSpeedDipPerSec, -240.0 * dpi);
            FacingRight = _vx < 0;
            _angularVelRad = (Math.Abs(_vx) > 20.0 ? Math.Sign(_vx) : 1.0) * Math.Clamp(PetMotionMath.Hypot(_vx, _vy) / (210.0 * dpi), 3.0, 14.0);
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
        ArgumentNullException.ThrowIfNull(monitor);
        if (State == PetState.Drag || !double.IsFinite(newVx) || !double.IsFinite(newVy))
        {
            return;
        }

        double dpi = PetMotionMath.SafeDpi(monitor.DpiScale);
        _vx = Math.Clamp(newVx, -MaxThrowSpeedDipPerSec, MaxThrowSpeedDipPerSec);
        _vy = Math.Clamp(newVy, -MaxThrowSpeedDipPerSec, MaxThrowSpeedDipPerSec);
        if (State == PetState.Fall)
        {
            _angularVelRad = (Math.Abs(_vx) > 20.0 ? Math.Sign(_vx) : 1.0) * Math.Clamp(PetMotionMath.Hypot(_vx, _vy) / (220.0 * dpi), 2.5, 16.0);
        }
    }

    /// <summary>Stops horizontal walk gently to face and greet a passing companion pet.</summary>
    public void TriggerCompanionGreeting(double otherX, bool playSpecial, bool emitGreetBubble)
    {
        if (State is PetState.Drag or PetState.Fall or PetState.Climb || !double.IsFinite(otherX))
        {
            return;
        }

        _vx = 0;
        _cursorPlay.ClearChase();
        FacingRight = otherX >= _x;
        PetState greetingState = playSpecial && SupportsSpecialClips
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
        bool allowCursorControl = true,
        bool isSystemBusy = false)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        // Sanitize non-finite dt & cursor coordinates so simulation invariants can never poison to NaN.
        double dt = double.IsFinite(dtSeconds) ? Math.Clamp(dtSeconds, 0.0, MaxDeltaSeconds) : 0.0;
        double dpi = PetMotionMath.SafeDpi(monitor.DpiScale);
        double margin = GetScaledHalfWidth(dpi);
        CursorSnapshot? safeCursor = SanitizeCursor(cursor);

        TickCooldowns(dt);

        if (_windowSurface.UpdateAttachedWindowRider(
            dt, dpi, margin, monitor, _settings, State, windowInfos, attachedWindowState, _random,
            ref _x, ref _y, ref _walkTargetX,
            out double ejectVx, out double ejectVy, out double ejectAngularVel))
        {
            _vx = ejectVx;
            _vy = ejectVy;
            _angularVelRad = ejectAngularVel;
            EnterState(PetState.Fall, forceRestart: true);
            InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Drag));
        }

        _stateTimer += dt;

        if (_cursorPlay.IsControllingCursor)
        {
            if (_cursorPlay.StepActiveGrab(this, dt, dpi, margin, monitor, windowPlatforms, windowInfos, safeCursor, allowCursorControl))
            {
                _animation.Advance(dt, _cursorPlay.AnimationSpeedMultiplier(State, IsUsingRunClip));
                UpdateAudioVibe(dt, dpi, audioPeakLevel);
                _squashSpring.Step(dt);
                return CurrentPose;
            }
        }
        else if (_cursorPlay.IsLeapingToCatch)
        {
            StepFallAndBounce(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
            _cursorPlay.TryCatchDuringLeap(this, dt, dpi, monitor, windowPlatforms, windowInfos, safeCursor, allowCursorControl);
            _animation.Advance(dt, _cursorPlay.AnimationSpeedMultiplier(State, IsUsingRunClip));
            UpdateAudioVibe(dt, dpi, audioPeakLevel);
            _squashSpring.Step(dt);
            return CurrentPose;
        }
        else if (_cursorPlay.TryHandleFastDodge(this, dpi, margin, monitor, windowPlatforms, windowInfos, safeCursor))
        {
            _animation.Advance(dt);
            _squashSpring.Step(dt);
            return CurrentPose;
        }
        else
        {
            _cursorPlay.TryStartHoverGrab(this, dt, dpi, margin, monitor, windowPlatforms, windowInfos, safeCursor, allowCursorControl);
        }

        StepStateBehavior(dt, dpi, margin, monitor, windowPlatforms, windowInfos, safeCursor, allowCursorControl, isSystemBusy);

        _animation.Advance(dt, _cursorPlay.AnimationSpeedMultiplier(State, IsUsingRunClip));
        UpdateAudioVibe(dt, dpi, audioPeakLevel);
        _squashSpring.Step(dt);
        return CurrentPose;
    }

    private bool IsUsingRunClip =>
        string.Equals(_animation.CurrentClipKey, "run", StringComparison.OrdinalIgnoreCase);

    /// <summary>Current pose without advancing time.</summary>
    public PetPose CurrentPose => new(
        _x,
        _y - _audioVibe.VisualLiftPx,
        FacingRight,
        State,
        _animation.CurrentClipKey,
        _animation.CurrentFrameIndex,
        _animation.CurrentRow,
        _animation.CurrentColumn,
        _animation.CurrentSheet,
        _rotationRad + _audioVibe.VisualTiltRad,
        _squashSpring.ScaleX,
        _squashSpring.ScaleY);

    /// <summary>Begins dragging from cursor screen coordinate.</summary>
    public void StartDrag(double cursorX, double cursorY)
    {
        _cursorPlay.CancelGrab(cooldownSec: 8.0);
        double safeCx = PetMotionMath.FiniteOr(cursorX, _x);
        double safeCy = PetMotionMath.FiniteOr(cursorY, _y);

        _dragOffsetX = _x - safeCx;
        _dragOffsetY = _y - safeCy;
        _dragDirAccumX = 0;
        _dragElapsedSec = 0;
        _dragVelocity.Reset();
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _isSlidingOnSurface = false;
        _bounceCountThisFall = 0;
        _audioVibe.Reset();
        _squashSpring.Kick(2.2);
        _dragVelocity.Record(_x, _y, 0);
        EnterState(PetState.Drag, forceRestart: true);
        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Drag));
    }

    /// <summary>Updates position smoothly while dragged by the user's cursor.</summary>
    public void UpdateDrag(double cursorX, double cursorY, double dtSeconds)
    {
        if (State != PetState.Drag || !double.IsFinite(cursorX) || !double.IsFinite(cursorY))
        {
            return;
        }

        double newX = cursorX + _dragOffsetX;
        double newY = cursorY + _dragOffsetY;
        if (!double.IsFinite(newX) || !double.IsFinite(newY))
        {
            return;
        }

        double dx = newX - _x;
        double dy = newY - _y;
        double safeDt = double.IsFinite(dtSeconds) ? Math.Clamp(dtSeconds, 0.0005, 0.25) : 0.016;
        _dragElapsedSec += safeDt;

        if (double.IsFinite(dtSeconds) && dtSeconds > 0.0005)
        {
            double maxInst = _settings.EnableThrowBounce ? MaxThrowSpeedDipPerSec * 2.0 : 1200.0;
            double instVx = Math.Clamp(dx / safeDt, -maxInst, maxInst);
            double instVy = Math.Clamp(dy / safeDt, -maxInst, maxInst);
            double alpha = 1.0 - Math.Exp(-safeDt * 22.0);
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
        _dragVelocity.Record(newX, newY, _dragElapsedSec);
    }

    /// <summary>Releases drag and either grabs a wall, launches with throw velocity &amp; spin, or settles cleanly.</summary>
    public void EndDrag(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms = null,
        double secondsSinceLastMove = 0.0,
        IReadOnlyList<WindowPlatformInfo>? windowInfos = null)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (State != PetState.Drag)
        {
            return;
        }

        double dpi = PetMotionMath.SafeDpi(monitor.DpiScale);
        double safeIdleSec = double.IsFinite(secondsSinceLastMove) ? secondsSinceLastMove : 1.0;
        _isSlidingOnSurface = false;
        _bounceCountThisFall = 0;

        if (!_settings.EnableThrowBounce || _settings.MovementMode != MovementMode.FreeRoam)
        {
            _vx = 0;
            _vy = 0;
            _rotationRad = 0;
            _angularVelRad = 0;
        }
        else if (safeIdleSec > 0.14)
        {
            _vx = 0;
            _vy = 0;
            _angularVelRad = 0;
        }
        else
        {
            (_vx, _vy) = _dragVelocity.ComputeThrowVelocity(dpi, _vx, _vy, MaxThrowSpeedDipPerSec);

            double throwSpeed = PetMotionMath.Hypot(_vx, _vy);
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
        double launchSpeed = PetMotionMath.Hypot(_vx, _vy);

        ClampHorizontal(monitor);
        if (_y > monitor.WorkArea.Bottom)
        {
            _y = monitor.WorkArea.Bottom;
        }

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
                _windowSurface.TryFindLandingWindow(_y - 16.0, _y + 16.0, _x, halfW, monitor, windowPlatforms, windowInfos, out double snapY, out WindowPlatformInfo snapWin))
            {
                _y = snapY;
                _vx = 0;
                _vy = 0;
                _rotationRad = 0;
                _angularVelRad = 0;
                if (snapWin.Handle != nint.Zero)
                {
                    _windowSurface.Attach(snapWin);
                }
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
        _y = PetMotionMath.ClampPreferMax(_y, monitor.WorkArea.Top + GetScaledHalfHeight(dpi), monitor.WorkArea.Bottom);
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

        _cursorPlay.CancelGrab(cooldownSec: 8.0);
        _squashSpring.Kick(2.4);
        EnterState(State == PetState.Sleep ? PetState.Surprised : PetState.Happy, forceRestart: true);
        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Click));
    }

    /// <summary>Handles a double click on opaque pixels.</summary>
    public void HandleDoubleClick()
    {
        if (State == PetState.Drag)
        {
            return;
        }

        _squashSpring.Kick(3.0);
        EnterState(SupportsSpecialClips ? PetState.Action : PetState.Happy, forceRestart: true);
        InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Pet));
    }

    /// <summary>Detects back-and-forth petting strokes across the character.</summary>
    public void NotifyMouseHoverMove(double cursorX)
    {
        if (!double.IsFinite(cursorX) || State is PetState.Drag or PetState.Fall || _pettingCooldown > 0)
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
                _squashSpring.Kick(2.0);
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
        ArgumentNullException.ThrowIfNull(monitor);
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
            _y = PetMotionMath.ClampPreferMax(_y, minY, monitor.WorkArea.Bottom);
        }
    }

    private static CursorSnapshot? SanitizeCursor(CursorSnapshot? raw)
    {
        if (raw is not { IsValid: true } c || !double.IsFinite(c.X) || !double.IsFinite(c.Y))
        {
            return null;
        }

        double speed = PetMotionMath.FiniteOr(c.SpeedPxPerSec, 0.0);
        double extDelta = PetMotionMath.FiniteOr(c.UserExternalDeltaPx, 0.0);
        return speed == c.SpeedPxPerSec && extDelta == c.UserExternalDeltaPx
            ? c
            : new CursorSnapshot(c.X, c.Y, speed, true, c.AnyButtonDown, extDelta);
    }

    private void TickCooldowns(double dt)
    {
        if (_pettingCooldown > 0) _pettingCooldown = Math.Max(0, _pettingCooldown - dt);
        if (_justWallHoppedCooldown > 0) _justWallHoppedCooldown = Math.Max(0, _justWallHoppedCooldown - dt);
        if (_impactDialogueCooldown > 0) _impactDialogueCooldown = Math.Max(0, _impactDialogueCooldown - dt);

        if (_hasHoverBaseline)
        {
            _hoverResetTimer -= dt;
            if (_hoverResetTimer <= 0)
            {
                _hasHoverBaseline = false;
            }
        }

        _windowSurface.TickCooldowns(dt);
        _cursorPlay.TickCooldowns(dt);
    }

    private void UpdateAudioVibe(double dt, double dpi, double audioPeakLevel)
    {
        bool eligible = _settings.EnableAudioVibe && State is PetState.Idle or PetState.Sit or PetState.Happy;
        double prevLift = _audioVibe.VisualLiftPx;
        _audioVibe.Update(dt, dpi, audioPeakLevel, _settings.EnableAudioVibe, eligible);
        if (eligible && _audioVibe.VisualLiftPx - prevLift > 0.75 * dpi && !_squashSpring.IsActive)
        {
            _squashSpring.Kick(0.55);
        }
    }

    private void StepStateBehavior(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor,
        bool allowCursorControl,
        bool isSystemBusy)
    {
        if (State is PetState.Idle or PetState.Sit && !_wakingUp)
        {
            if (isSystemBusy && _manifest.Animations.ContainsKey("loading"))
            {
                if (!_showingLoading)
                {
                    _showingLoading = true;
                    _animation.SetClip(_manifest, "loading", "idle", forceRestart: true);
                }
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
                return;
            }

            if (_showingLoading)
            {
                _showingLoading = false;
                _animation.SetClip(_manifest, StateToClipKey(State), "idle", forceRestart: false);
            }
        }

        switch (State)
        {
            case PetState.Idle:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
                if (_wakingUp)
                {
                    if (_animation.IsOneShotCompleted || _stateTimer >= _stateDuration)
                    {
                        _wakingUp = false;
                        _stateTimer = 0;
                        _stateDuration = GetIdleDuration();
                        _animation.SetClip(_manifest, "idle", "idle", forceRestart: true);
                    }
                    break;
                }
                if (State == PetState.Idle && _stateTimer >= _stateDuration)
                {
                    ChooseNextAutonomousState(monitor, windowPlatforms, windowInfos, cursor, allowCursorControl);
                }
                break;

            case PetState.Walk:
                StepWalk(dt, dpi, margin, monitor, windowPlatforms, windowInfos, cursor, allowCursorControl);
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
                if (_sleepEntering)
                {
                    if (_animation.IsOneShotCompleted || _stateTimer >= _animation.CurrentClipNaturalDurationSeconds)
                    {
                        _sleepEntering = false;
                        _stateTimer = 0;
                        _stateDuration = GetSleepDuration();
                        _animation.SetClip(_manifest, "sleep", "idle", forceRestart: true);
                    }
                    break;
                }
                if (State == PetState.Sleep && _stateTimer >= _stateDuration)
                {
                    if (_manifest.Animations.ContainsKey("wake_up"))
                    {
                        EnterState(PetState.Idle, forceRestart: true);
                        _wakingUp = true;
                        _animation.SetClip(_manifest, "wake_up", "idle", forceRestart: true);
                        _stateDuration = Math.Clamp(_animation.CurrentClipNaturalDurationSeconds, 0.5, 4.0);
                    }
                    else
                    {
                        EnterState(PetState.Idle);
                    }
                }
                break;

            case PetState.Climb:
                StepClimb(dt, dpi, margin, monitor);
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
                break;
        }
    }

    private void StepWalk(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor,
        bool allowCursorControl)
    {
        if (_settings.MovementMode == MovementMode.Pinned)
        {
            _cursorPlay.ClearChase();
            EnterState(PetState.Idle);
            return;
        }

        (double surfLeft, double surfRight, bool isTaskbar) = ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
        double minWalkX = surfLeft + margin;
        double maxWalkX = Math.Max(minWalkX, surfRight - margin);

        if (_cursorPlay.IsChasingCursor)
        {
            _cursorPlay.AdvanceChaseTimer(dt);
            if (cursor is { IsValid: true } c &&
                ((_cursorPlay.IsApproachMode && allowCursorControl && !c.AnyButtonDown) || Math.Abs(c.Y - _y) <= 320.0 * dpi))
            {
                double stopOffset = _cursorPlay.IsApproachMode ? 0.0 : (c.X >= _x ? -44.0 * dpi : 44.0 * dpi);
                _walkTargetX = PetMotionMath.ClampCenter(c.X + stopOffset, minWalkX, maxWalkX);
            }
        }

        _walkTargetX = PetMotionMath.ClampCenter(_walkTargetX, minWalkX, maxWalkX);

        double walkMult = _cursorPlay.IsChasingCursor ? (_cursorPlay.IsApproachMode ? 3.15 : 1.95) : 1.0;
        double speedPx = _settings.WalkSpeedDipPerSec * dpi * walkMult;
        double diff = _walkTargetX - _x;
        if (Math.Abs(diff) <= Math.Max(4.0, speedPx * dt))
        {
            _x = _walkTargetX;
            _vx = 0;

            if (_cursorPlay.IsChasingCursor)
            {
                bool wasApproach = _cursorPlay.IsApproachMode;
                _cursorPlay.ClearChase();

                double spriteTopAtArrival = _y - (_manifest.FrameHeight * _settings.Scale * dpi * _manifest.Anchor.Y);
                if (allowCursorControl && _cursorPlay.CanStartGrab(this, cursor, dpi, allowHighAltitude: true) &&
                    (wasApproach || _random.NextDouble() < 0.72))
                {
                    CursorSnapshot arrivedCursor = cursor!.Value;
                    if (arrivedCursor.Y < spriteTopAtArrival - (65.0 * dpi) &&
                        _settings.EnableGravity &&
                        _settings.MovementMode == MovementMode.FreeRoam)
                    {
                        _cursorPlay.StartLeap(this, arrivedCursor, dpi, GravityDipPerSec2);
                    }
                    else
                    {
                        _cursorPlay.StartGrab(this, arrivedCursor, dpi, monitor, windowPlatforms, windowInfos);
                    }
                }
                else
                {
                    PetState pounceState = SupportsSpecialClips && _random.NextDouble() < 0.45 ? PetState.Action : PetState.Happy;
                    EnterState(pounceState, forceRestart: true);
                }
                return;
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
        else if (_cursorPlay.IsChasingCursor && _cursorPlay.ChaseElapsed >= 12.0)
        {
            _vx = 0;
            _cursorPlay.ClearChase();
            EnterState(PetState.Idle);
        }
        else
        {
            FacingRight = diff > 0;
            _animation.SetClip(_manifest, StateToClipKey(PetState.Walk), "walk");
            _vx = FacingRight ? speedPx : -speedPx;
            _x = PetMotionMath.ClampCenter(_x + (_vx * dt), minWalkX, maxWalkX);
        }

        EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
    }

    private void StepClimb(double dt, double dpi, double margin, MonitorDescriptor monitor)
    {
        double climbSpeedPx = 88.0 * dpi;
        double edgeInset = Math.Max(14.0 * dpi, margin * 0.68);
        _x = _climbRightWall
            ? Math.Max(monitor.WorkArea.Left, monitor.WorkArea.Right - edgeInset)
            : Math.Min(monitor.WorkArea.Right, monitor.WorkArea.Left + edgeInset);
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
            double topLimit = Math.Min(monitor.WorkArea.Bottom, monitor.WorkArea.Top + (GetScaledHalfHeight(dpi) * 1.4));
            if (_y <= Math.Max(_climbTargetY, topLimit) || _stateTimer >= _stateDuration)
            {
                _vx = (_climbRightWall ? -1.0 : 1.0) * 165.0 * dpi;
                _vy = -120.0 * dpi;
                _justWallHoppedCooldown = 0.45;
                FacingRight = !_climbRightWall;
                EnterState(PetState.Fall, forceRestart: true);
            }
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
        bool canSpecial = _settings.AllowIdleActions && SupportsSpecialClips;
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

            if (canSpecial && rollPinned < specialCutoff) EnterState(PetState.Action);
            else if (rollPinned < sitCutoff) EnterState(PetState.Sit);
            else if (rollPinned < sleepCutoff) EnterState(PetState.Sleep);
            else EnterState(PetState.Idle);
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
            double dpi = PetMotionMath.SafeDpi(monitor.DpiScale);
            double margin = GetScaledHalfWidth(dpi) + (16.0 * dpi);
            double minX = surfLeft + margin;
            double maxX = Math.Max(minX, surfRight - margin);
            double span = maxX - minX;
            double climbBias = _settings.ActivityFrequency == ActivityFrequency.Lively ? 0.32 : 0.22;

            double chaseProb = _settings.EnableCursorControl && allowCursorControl ? 0.52 : 0.28;
            double chaseMaxVert = _settings.EnableCursorControl && allowCursorControl ? monitor.WorkArea.Height : 280.0 * dpi;
            if ((_settings.EnableCursorPlay || (_settings.EnableCursorControl && allowCursorControl)) &&
                _cursorPlay.ChaseCooldown <= 0 &&
                cursor is { IsValid: true } c &&
                !c.AnyButtonDown &&
                c.X >= minX && c.X <= maxX &&
                Math.Abs(c.Y - _y) <= chaseMaxVert &&
                Math.Abs(c.X - _x) >= 65.0 * dpi &&
                _random.NextDouble() < chaseProb)
            {
                bool approachToGrab = _settings.EnableCursorControl && allowCursorControl && !_settings.ClickThrough && _cursorPlay.GrabCooldown <= 0;
                double stopOffset = approachToGrab ? 0.0 : (c.X >= _x ? -44.0 * dpi : 44.0 * dpi);
                double targetX = PetMotionMath.ClampCenter(c.X + stopOffset, minX, maxX);
                _cursorPlay.BeginAutonomousChase(targetX, approachToGrab, this);
            }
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
        bool canSpecial = _settings.AllowIdleActions && SupportsSpecialClips;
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
        bool canSpecial = _settings.AllowIdleActions && SupportsSpecialClips;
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

        if (roll < sleepProb) EnterState(PetState.Sleep);
        else if (roll < sleepProb + actionProb) EnterState(PetState.Action);
        else EnterState(PetState.Idle);
    }

    private void EnterState(PetState newState, bool forceRestart = false)
    {
        State = newState;
        _stateTimer = 0;
        _sleepEntering = false;
        _wakingUp = false;
        _showingLoading = false;
        if (newState != PetState.Walk)
        {
            _cursorPlay.ClearChase();
        }
        if (newState != PetState.Fall)
        {
            _cursorPlay.ClearLeap();
        }
        if (newState is PetState.Drag or PetState.Climb or PetState.Fall)
        {
            _windowSurface.ClearAttachment();
        }
        if (newState is not (PetState.Drag or PetState.Fall))
        {
            _rotationRad = 0;
            _angularVelRad = 0;
            _isSlidingOnSurface = false;
        }

        string clipKey;
        if (newState == PetState.Action)
        {
            clipKey = SelectNextSpecialClipKey();
        }
        else if (newState == PetState.Sleep && _manifest.Animations.ContainsKey("lie_down"))
        {
            clipKey = "lie_down";
            _sleepEntering = true;
        }
        else
        {
            clipKey = StateToClipKey(newState);
        }
        _animation.SetClip(_manifest, clipKey, "idle", forceRestart);

        if (newState == PetState.Surprised) _squashSpring.Kick(2.4);
        else if (newState == PetState.Happy) _squashSpring.Kick(1.6);
        else if (newState == PetState.Action) _squashSpring.Kick(1.8);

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
        if (naturalDuration <= 0.05) return minTargetSeconds;
        if (naturalDuration >= hardCapSeconds) return Math.Min(naturalDuration, 12.0);
        if (naturalDuration >= maxTargetSeconds) return naturalDuration;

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

        int start = _random.NextInt(0, specials.Count);
        string selected = specials[start];
        if (string.Equals(selected, _lastSpecialClipKey, StringComparison.OrdinalIgnoreCase))
        {
            selected = specials[(start + 1) % specials.Count];
        }

        _lastSpecialClipKey = selected;
        return selected;
    }

    private string StateToClipKey(PetState state) => state switch
    {
        PetState.Idle => "idle",
        PetState.Walk => (_cursorPlay.IsChasingCursor || (_cursorPlay.IsControllingCursor && _cursorPlay.ActiveStyle != CursorInteractionStyle.Carry)) &&
                         _manifest.Animations.ContainsKey("run")
            ? "run"
            : (!FacingRight && _manifest.Animations.ContainsKey("walkLeft")
                ? "walkLeft"
                : (_manifest.Animations.ContainsKey("walk") ? "walk" : "walkLeft")),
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
        double dpi = PetMotionMath.SafeDpi(monitor.DpiScale);
        double minClimbTop = Math.Min(monitor.WorkArea.Bottom, monitor.WorkArea.Top + (GetScaledHalfHeight(dpi) * 1.6));
        double maxClimbEnd = Math.Max(minClimbTop, monitor.WorkArea.Bottom - (160.0 * dpi));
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
            _climbTargetY = minClimbTop + (_random.NextDouble() * Math.Max(0.0, (maxClimbEnd - minClimbTop) * 0.65));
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
        bool leapOrCatch = _cursorPlay.IsLeapingToCatch || _cursorPlay.IsGrabInMidAir;

        _vx *= Math.Pow(_settings.EnableThrowBounce ? 0.88 : 0.25, dt);
        _vy = Math.Clamp(_vy + (gravityPx * dt), -maxSpeedPx, maxSpeedPx);
        _x += _vx * dt;
        _y += _vy * dt;

        if (_settings.EnableThrowBounce && !leapOrCatch)
        {
            _rotationRad = PetMotionMath.WrapAngleRadians(_rotationRad + (_angularVelRad * dt));
            _angularVelRad *= Math.Pow(0.75, dt);

            if (PetMotionMath.Hypot(_vx, _vy) < 420.0 * dpi && Math.Abs(_angularVelRad) < 2.2)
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
        double maxWallX = monitor.WorkArea.Right - margin;
        if (minWallX > maxWallX)
        {
            _x = (monitor.WorkArea.Left + monitor.WorkArea.Right) * 0.5;
            _vx = 0;
        }
        else if (_x < minWallX || _x > maxWallX)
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
                double impactSpeed = PetMotionMath.Hypot(preVx, _vy);
                _angularVelRad = (hitRight ? -1.0 : 1.0) * Math.Clamp(impactSpeed / (155.0 * dpi), 3.0, 20.0) * (0.75 + (_random.NextDouble() * 0.5));
                FacingRight = _vx > 0;
                _bounceCountThisFall++;
                if (Math.Abs(_rotationRad) < 0.25 && Math.Abs(_angularVelRad) < 1.5)
                {
                    _squashSpring.Kick(1.3); // Gentle horizontal squish against a vertical wall when mostly upright.
                }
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
            if ((nearLeft || nearRight) && PetMotionMath.Hypot(_vx, _vy) < WallCatchMaxSpeedDipPerSec * dpi)
            {
                StartWallClimb(nearRight, monitor, allowDown: true);
                return;
            }
        }

        double minCeilingY = Math.Min(monitor.WorkArea.Bottom, monitor.WorkArea.Top + Math.Max(36.0 * dpi, _manifest.FrameHeight * _settings.Scale * dpi * _manifest.Anchor.Y * 0.85));
        if (_y < minCeilingY && _vy < 0)
        {
            _y = minCeilingY;
            if (_settings.EnableThrowBounce && !leapOrCatch)
            {
                double impactVy = Math.Abs(_vy);
                _vy = impactVy * CeilingBounceRestitution;
                _vx += (_random.NextDouble() - 0.5) * Math.Min(480.0 * dpi, impactVy * 0.45);
                _angularVelRad += (_random.NextDouble() - 0.5) * 9.0;
                _bounceCountThisFall++;
                if (Math.Abs(_rotationRad) < 0.25 && Math.Abs(_angularVelRad) < 1.5)
                {
                    _squashSpring.Kick(-1.4);
                }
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
                         _windowSurface.TryFindLandingWindow(prevY, _y, _x, margin, monitor, windowPlatforms, windowInfos, out landingY, out landedWin);
        if (hitWindow || _y >= monitor.WorkArea.Bottom)
        {
            double surfaceY = hitWindow ? landingY : monitor.WorkArea.Bottom;
            double impactVy = _vy;
            _y = surfaceY;

            if (!leapOrCatch && _settings.EnableThrowBounce && impactVy > MinVerticalBounceDipPerSec * dpi)
            {
                _vy = -impactVy * FloorBounceRestitution;
                _vx *= 0.82;
                _angularVelRad = impactVy >= 650.0 * dpi
                    ? (Math.Abs(_vx) > 120.0 * dpi ? (_vx / (140.0 * dpi)) : (_random.NextDouble() < 0.5 ? -4.5 : 4.5))
                    : 0;
                _bounceCountThisFall++;
                if (Math.Abs(_rotationRad) < 0.35)
                {
                    _squashSpring.Kick(-Math.Clamp(impactVy / (420.0 * dpi), 1.3, 3.0));
                }
                TryTriggerImpactReaction(impactVy, dpi);
            }
            else if (!leapOrCatch && _settings.EnableThrowBounce && Math.Abs(_vx) > 120.0 * dpi)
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
        _vx = Math.Abs(_vx) <= frictionStep ? 0 : _vx - (Math.Sign(_vx) * frictionStep);

        _x += _vx * dt;
        _rotationRad = PetMotionMath.WrapAngleRadians(_rotationRad) * Math.Exp(-dt * 16.0);
        if (Math.Abs(_rotationRad) < 0.015)
        {
            _rotationRad = 0;
        }

        double minWallX = monitor.WorkArea.Left + margin;
        double maxWallX = monitor.WorkArea.Right - margin;
        if (minWallX > maxWallX)
        {
            _x = (monitor.WorkArea.Left + monitor.WorkArea.Right) * 0.5;
            _vx = 0;
        }
        else if (_x < minWallX || _x > maxWallX)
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

        WindowPlatformInfo? currentWin = null;
        if (_y < monitor.WorkArea.Bottom - 4)
        {
            currentWin = _windowSurface.FindSupportedPlatform(_x, _y, margin, _settings.PerchOnWindows, windowPlatforms, windowInfos);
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
        if (_cursorPlay.IsLeapingToCatch || _cursorPlay.IsGrabInMidAir || _justWallHoppedCooldown > 0 || !CanStartWallClimb())
        {
            return false;
        }

        if (_y >= monitor.WorkArea.Bottom - (60.0 * dpi))
        {
            return false;
        }

        double postSpeed = PetMotionMath.Hypot(preVx * WallBounceRestitution, vy);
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
        _squashSpring.Kick(-Math.Clamp(1.3 + (_bounceCountThisFall * 0.4), 1.3, 3.0));
        _vx = 0;
        _vy = 0;
        _rotationRad = 0;
        _angularVelRad = 0;
        _isSlidingOnSurface = false;
        _bounceCountThisFall = 0;

        EnterState(hardImpact && _manifest.Animations.ContainsKey("surprised") ? PetState.Surprised : PetState.Idle, hardImpact);

        if (windowInfo is WindowPlatformInfo w && w.Handle != nint.Zero)
        {
            _windowSurface.Attach(w);
        }

        PositionCommitted?.Invoke(_x, _y);
    }

    private void TryTriggerImpactReaction(double impactSpeedPxPerSec, double dpi)
    {
        if (impactSpeedPxPerSec > 1050.0 * dpi && _impactDialogueCooldown <= 0)
        {
            _impactDialogueCooldown = 2.8;
            InteractionTriggered?.Invoke(new PetInteractionEvent(DialogueCategory.Drag));
        }
    }

    private (double Left, double Right, bool IsTaskbar) ResolveSurfaceHorizontalBounds(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos) =>
        _windowSurface.ResolveHorizontalBounds(
            _x,
            _y,
            GetScaledHalfWidth(PetMotionMath.SafeDpi(monitor.DpiScale)),
            _settings.PerchOnWindows,
            monitor,
            windowPlatforms,
            windowInfos);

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
            _windowSurface.ClearAttachment();
            return;
        }

        if (_settings.PerchOnWindows)
        {
            double margin = GetScaledHalfWidth(PetMotionMath.SafeDpi(monitor.DpiScale));
            WindowPlatformInfo? found = _windowSurface.FindSupportedPlatform(_x, _y, margin, perchOnWindows: true, windowPlatforms, windowInfos);
            if (found is WindowPlatformInfo w)
            {
                if (_windowSurface.AttachedWindowHandle == nint.Zero && w.Handle != nint.Zero)
                {
                    _windowSurface.Attach(w);
                }
                return;
            }
        }

        _windowSurface.ClearAttachment();
        EnterState(PetState.Fall);
    }

    private void ClampHorizontal(MonitorDescriptor monitor)
    {
        double halfW = GetScaledHalfWidth(monitor.DpiScale);
        _x = PetMotionMath.ClampCenter(_x, monitor.WorkArea.Left + halfW, monitor.WorkArea.Right - halfW);
    }

    private double GetScaledHalfWidth(double dpiScale) =>
        _manifest.FrameWidth * _settings.Scale * PetMotionMath.SafeDpi(dpiScale) * 0.35;

    private double GetScaledHalfHeight(double dpiScale) =>
        _manifest.FrameHeight * _settings.Scale * PetMotionMath.SafeDpi(dpiScale) * 0.5;
}
