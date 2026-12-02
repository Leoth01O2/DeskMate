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
    private const double GravityDipPerSec2 = 1650.0;
    private const double MaxFallSpeedDipPerSec = 1200.0;
    private const double PettingWindowSeconds = 0.85;

    private readonly IRandomSource _random;
    private readonly AnimationPlayer _animation = new();

    private CharacterManifest _manifest;
    private AppSettings _settings;

    private double _x;
    private double _y;
    private double _vx;
    private double _vy;
    private double _walkTargetX;
    private double _stateTimer;
    private double _stateDuration;
    private double _dragOffsetX;
    private double _dragOffsetY;
    private double _dragDirAccumX;
    private bool _climbRightWall;
    private double _climbTargetY;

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

    /// <summary>Bottom-center X coordinate in physical screen pixels.</summary>
    public double BottomCenterX => _x;

    /// <summary>Bottom-center Y coordinate in physical screen pixels.</summary>
    public double BottomCenterY => _y;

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

        if (_settings.MovementMode == MovementMode.Pinned && State == PetState.Walk)
        {
            EnterState(PetState.Idle);
        }

        EnsureInsideMonitor(currentMonitor);
    }

    /// <summary>Moves the pet cleanly to the center-bottom of the specified monitor.</summary>
    public void SummonToCenter(MonitorDescriptor monitor)
    {
        _vx = 0;
        _vy = 0;
        _x = monitor.WorkArea.Left + (monitor.WorkArea.Width * 0.5);
        _y = monitor.WorkArea.Bottom;
        EnterState(PetState.Happy, forceRestart: true);
        PositionCommitted?.Invoke(_x, _y);
    }

    /// <summary>Advances physics, AI transitions, and frame playback.</summary>
    /// <returns>Current pose snapshot for rendering.</returns>
    public PetPose Step(double dtSeconds, MonitorDescriptor monitor, IReadOnlyList<ScreenRect>? windowPlatforms = null)
    {
        // Clamp delta time to prevent teleporting after OS sleep/freeze.
        double dt = Math.Clamp(dtSeconds, 0.0, MaxDeltaSeconds);

        if (_pettingCooldown > 0)
        {
            _pettingCooldown = Math.Max(0, _pettingCooldown - dt);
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

        _stateTimer += dt;
        double dpi = Math.Max(0.5, monitor.DpiScale);
        double margin = GetScaledHalfWidth(dpi);

        switch (State)
        {
            case PetState.Idle:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms);
                if (State == PetState.Idle && _stateTimer >= _stateDuration)
                {
                    ChooseNextAutonomousState(monitor, windowPlatforms);
                }
                break;

            case PetState.Walk:
                if (_settings.MovementMode == MovementMode.Pinned)
                {
                    EnterState(PetState.Idle);
                    break;
                }

                (double surfLeft, double surfRight, bool isTaskbar) = ResolveSurfaceHorizontalBounds(monitor, windowPlatforms);
                double minWalkX = surfLeft + margin;
                double maxWalkX = Math.Max(minWalkX, surfRight - margin);
                _walkTargetX = Math.Clamp(_walkTargetX, minWalkX, maxWalkX);

                double speedPx = _settings.WalkSpeedDipPerSec * dpi;
                double diff = _walkTargetX - _x;
                if (Math.Abs(diff) <= Math.Max(2.0, speedPx * dt))
                {
                    _x = _walkTargetX;
                    _vx = 0;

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
                else
                {
                    FacingRight = diff > 0;
                    _animation.SetClip(_manifest, StateToClipKey(PetState.Walk), "walk");
                    _vx = FacingRight ? speedPx : -speedPx;
                    _x = Math.Clamp(_x + (_vx * dt), minWalkX, maxWalkX);
                }

                EnsureOnSurfaceIfGravity(monitor, windowPlatforms);
                break;

            case PetState.Sit:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms);
                if (State == PetState.Sit && _stateTimer >= _stateDuration)
                {
                    ChoosePostSitState();
                }
                break;

            case PetState.Sleep:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms);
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
                _y -= climbSpeedPx * dt;

                double topLimit = monitor.WorkArea.Top + GetScaledHalfHeight(dpi) * 1.4;
                if (_y <= Math.Max(_climbTargetY, topLimit) || _stateTimer >= _stateDuration)
                {
                    // Hop gracefully inward off the wall back toward windows/taskbar.
                    _vx = (_climbRightWall ? -1.0 : 1.0) * 165.0 * dpi;
                    _vy = -120.0 * dpi;
                    FacingRight = !_climbRightWall;
                    EnterState(PetState.Fall, forceRestart: true);
                }
                break;

            case PetState.Fall:
                double gravityPx = GravityDipPerSec2 * dpi;
                double maxFallPx = MaxFallSpeedDipPerSec * dpi;
                double prevY = _y;

                _vx *= Math.Pow(0.25, dt);
                _vy = Math.Min(maxFallPx, _vy + (gravityPx * dt));
                _x += _vx * dt;
                _y += _vy * dt;

                ClampHorizontal(monitor);

                if (_vy > 0 && _settings.PerchOnWindows && windowPlatforms is not null && TryFindLandingWindow(prevY, _y, _x, margin, monitor, windowPlatforms, out double landingY))
                {
                    _y = landingY;
                    _vx = 0;
                    _vy = 0;
                    EnterState(PetState.Idle);
                    PositionCommitted?.Invoke(_x, _y);
                }
                else if (_y >= monitor.WorkArea.Bottom)
                {
                    _y = monitor.WorkArea.Bottom;
                    _vx = 0;
                    _vy = 0;
                    EnterState(PetState.Idle);
                    PositionCommitted?.Invoke(_x, _y);
                }
                break;

            case PetState.Happy:
            case PetState.Surprised:
            case PetState.Action:
            case PetState.Wave:
                EnsureOnSurfaceIfGravity(monitor, windowPlatforms);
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

        _animation.Advance(dt);
        return CurrentPose;
    }

    /// <summary>Current pose without advancing time.</summary>
    public PetPose CurrentPose => new(
        _x,
        _y,
        FacingRight,
        State,
        _animation.CurrentClipKey,
        _animation.CurrentFrameIndex,
        _animation.CurrentRow,
        _animation.CurrentColumn,
        _animation.CurrentSheet);

    /// <summary>Begins dragging from cursor screen coordinate.</summary>
    public void StartDrag(double cursorX, double cursorY)
    {
        _dragOffsetX = _x - cursorX;
        _dragOffsetY = _y - cursorY;
        _dragDirAccumX = 0;
        _vx = 0;
        _vy = 0;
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

        if (dtSeconds > 0.0005)
        {
            double instVx = Math.Clamp(dx / dtSeconds, -1200, 1200);
            double instVy = Math.Clamp(dy / dtSeconds, -1200, 1200);
            double alpha = 1.0 - Math.Exp(-dtSeconds * 16.0);
            _vx += (instVx - _vx) * alpha;
            _vy += (instVy - _vy) * alpha;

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
    }

    /// <summary>Releases drag and either grabs a wall, falls to a window/floor, or stays pinned.</summary>
    public void EndDrag(MonitorDescriptor monitor, IReadOnlyList<ScreenRect>? windowPlatforms = null, double secondsSinceLastMove = 0.0)
    {
        if (State != PetState.Drag)
        {
            return;
        }

        if (secondsSinceLastMove > 0.06)
        {
            _vx = 0;
            _vy = 0;
        }

        double dpi = Math.Max(0.5, monitor.DpiScale);
        double halfW = GetScaledHalfWidth(dpi);
        double wallSnapPx = halfW + (22.0 * dpi);

        bool nearLeftWall = (_x - monitor.WorkArea.Left) <= wallSnapPx;
        bool nearRightWall = (monitor.WorkArea.Right - _x) <= wallSnapPx;

        ClampHorizontal(monitor);
        if (_y > monitor.WorkArea.Bottom)
        {
            _y = monitor.WorkArea.Bottom;
        }

        if (_settings.MovementMode == MovementMode.FreeRoam &&
            (nearLeftWall || nearRightWall) &&
            _y < monitor.WorkArea.Bottom - (48.0 * dpi) &&
            CanStartWallClimb())
        {
            StartWallClimb(nearRightWall, monitor);
            return;
        }

        if (_settings.EnableGravity && _settings.MovementMode == MovementMode.FreeRoam)
        {
            if (_settings.PerchOnWindows && windowPlatforms is not null &&
                TryFindLandingWindow(_y - 16.0, _y + 16.0, _x, halfW, monitor, windowPlatforms, out double snapY))
            {
                _y = snapY;
                _vx = 0;
                _vy = 0;
                EnterState(PetState.Idle, forceRestart: true);
                PositionCommitted?.Invoke(_x, _y);
                return;
            }

            if (_y < monitor.WorkArea.Bottom - 2)
            {
                EnterState(PetState.Fall, forceRestart: true);
                return;
            }
        }

        _vx = 0;
        _vy = 0;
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

    /// <summary>Plays a friendly wave animation and fires a break reminder prompt.</summary>
    public void TriggerBreakReminder()
    {
        if (State is PetState.Drag or PetState.Fall)
        {
            return;
        }

        PetState target = _manifest.Animations.ContainsKey("wave") ? PetState.Wave : PetState.Happy;
        EnterState(target, forceRestart: true);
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

    private void ChooseNextAutonomousState(MonitorDescriptor monitor, IReadOnlyList<ScreenRect>? windowPlatforms)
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
            (double surfLeft, double surfRight, bool isTaskbar) = ResolveSurfaceHorizontalBounds(monitor, windowPlatforms);
            double margin = GetScaledHalfWidth(monitor.DpiScale) + (16.0 * monitor.DpiScale);
            double minX = surfLeft + margin;
            double maxX = Math.Max(minX, surfRight - margin);
            double span = maxX - minX;
            double climbBias = _settings.ActivityFrequency == ActivityFrequency.Lively ? 0.32 : 0.22;

            // Occasionally walk all the way to the screen edge to climb!
            if (isTaskbar && CanStartWallClimb() && _random.NextDouble() < climbBias && span > 40)
            {
                _walkTargetX = _x > (minX + span * 0.5) ? maxX : minX;
            }
            else
            {
                _walkTargetX = span > 20 ? minX + (_random.NextDouble() * span) : minX;
                if (Math.Abs(_walkTargetX - _x) < 40 * monitor.DpiScale && span > 100 * monitor.DpiScale)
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

    private void StartWallClimb(bool rightWall, MonitorDescriptor monitor)
    {
        double dpi = Math.Max(0.5, monitor.DpiScale);
        double minClimbTop = monitor.WorkArea.Top + (GetScaledHalfHeight(dpi) * 1.6);
        double maxClimbEnd = Math.Max(minClimbTop + 20, monitor.WorkArea.Bottom - (160.0 * dpi));
        _climbRightWall = rightWall;
        FacingRight = rightWall;
        _vx = 0;
        _vy = 0;
        _climbTargetY = minClimbTop + (_random.NextDouble() * Math.Max(20.0, (maxClimbEnd - minClimbTop) * 0.65));
        EnterState(PetState.Climb, forceRestart: true);
    }

    private (double Left, double Right, bool IsTaskbar) ResolveSurfaceHorizontalBounds(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms)
    {
        if (_y < monitor.WorkArea.Bottom - 6 && _settings.PerchOnWindows && windowPlatforms is not null)
        {
            double margin = GetScaledHalfWidth(monitor.DpiScale);
            foreach (ScreenRect plat in windowPlatforms)
            {
                if (Math.Abs(_y - plat.Top) <= 6.0 && _x >= plat.Left + margin - 6 && _x <= plat.Right - margin + 6)
                {
                    return (plat.Left, plat.Right, false);
                }
            }
        }

        return (monitor.WorkArea.Left, monitor.WorkArea.Right, true);
    }

    private static bool TryFindLandingWindow(
        double prevY,
        double newY,
        double x,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect> windowPlatforms,
        out double landingY)
    {
        foreach (ScreenRect plat in windowPlatforms)
        {
            if (plat.Top < monitor.WorkArea.Top + 40 || plat.Top >= monitor.WorkArea.Bottom - 20)
            {
                continue;
            }

            if (plat.Width < margin * 2.5)
            {
                continue;
            }

            if (x >= plat.Left + margin && x <= plat.Right - margin &&
                prevY <= plat.Top + 6.0 && newY >= plat.Top)
            {
                landingY = plat.Top;
                return true;
            }
        }

        landingY = 0;
        return false;
    }

    private void EnsureOnSurfaceIfGravity(MonitorDescriptor monitor, IReadOnlyList<ScreenRect>? windowPlatforms)
    {
        if (_settings.MovementMode != MovementMode.FreeRoam || !_settings.EnableGravity)
        {
            return;
        }

        if (_y >= monitor.WorkArea.Bottom - 2)
        {
            return;
        }

        if (_settings.PerchOnWindows && windowPlatforms is not null)
        {
            double margin = GetScaledHalfWidth(monitor.DpiScale);
            foreach (ScreenRect plat in windowPlatforms)
            {
                if (Math.Abs(_y - plat.Top) <= 6.0 && _x >= plat.Left + margin - 6 && _x <= plat.Right - margin + 6)
                {
                    return;
                }
            }
        }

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
}
