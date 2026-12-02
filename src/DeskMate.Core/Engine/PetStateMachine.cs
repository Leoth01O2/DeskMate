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
    public PetPose Step(double dtSeconds, MonitorDescriptor monitor)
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

        switch (State)
        {
            case PetState.Idle:
                EnsureOnFloorIfGravity(monitor);
                if (_stateTimer >= _stateDuration)
                {
                    ChooseNextAutonomousState(monitor);
                }
                break;

            case PetState.Walk:
                if (_settings.MovementMode == MovementMode.Pinned)
                {
                    EnterState(PetState.Idle);
                    break;
                }

                double speedPx = _settings.WalkSpeedDipPerSec * dpi;
                double diff = _walkTargetX - _x;
                if (Math.Abs(diff) <= Math.Max(2.0, speedPx * dt))
                {
                    _x = _walkTargetX;
                    _vx = 0;
                    EnterState(_random.NextDouble() < 0.45 ? PetState.Sit : PetState.Idle);
                }
                else
                {
                    FacingRight = diff > 0;
                    _vx = FacingRight ? speedPx : -speedPx;
                    _x += _vx * dt;
                    ClampHorizontal(monitor);
                }

                EnsureOnFloorIfGravity(monitor);
                break;

            case PetState.Sit:
                EnsureOnFloorIfGravity(monitor);
                if (_stateTimer >= _stateDuration)
                {
                    if (_settings.MovementMode == MovementMode.FreeRoam && _random.NextDouble() < 0.45)
                    {
                        EnterState(PetState.Sleep);
                    }
                    else if (_settings.MovementMode == MovementMode.Pinned && _random.NextDouble() < 0.6)
                    {
                        EnterState(PetState.Sleep);
                    }
                    else
                    {
                        EnterState(PetState.Idle);
                    }
                }
                break;

            case PetState.Sleep:
                EnsureOnFloorIfGravity(monitor);
                if (_stateTimer >= _stateDuration)
                {
                    EnterState(PetState.Idle);
                }
                break;

            case PetState.Fall:
                double gravityPx = GravityDipPerSec2 * dpi;
                double maxFallPx = MaxFallSpeedDipPerSec * dpi;

                _vx *= Math.Pow(0.25, dt);
                _vy = Math.Min(maxFallPx, _vy + (gravityPx * dt));
                _x += _vx * dt;
                _y += _vy * dt;

                ClampHorizontal(monitor);
                if (_y >= monitor.WorkArea.Bottom)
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
                EnsureOnFloorIfGravity(monitor);
                if (_animation.IsOneShotCompleted || _stateTimer >= _stateDuration)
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

    /// <summary>Releases drag and either falls to floor or stays pinned.</summary>
    public void EndDrag(MonitorDescriptor monitor)
    {
        if (State != PetState.Drag)
        {
            return;
        }

        ClampHorizontal(monitor);
        if (_y > monitor.WorkArea.Bottom)
        {
            _y = monitor.WorkArea.Bottom;
        }

        if (_settings.EnableGravity && _settings.MovementMode == MovementMode.FreeRoam && _y < monitor.WorkArea.Bottom - 2)
        {
            EnterState(PetState.Fall, forceRestart: true);
        }
        else
        {
            _vx = 0;
            _vy = 0;
            _y = Math.Clamp(_y, monitor.WorkArea.Top + GetScaledHalfHeight(monitor.DpiScale), monitor.WorkArea.Bottom);
            EnterState(PetState.Idle, forceRestart: true);
            PositionCommitted?.Invoke(_x, _y);
        }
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

        PetState target = _manifest.Animations.ContainsKey("action") ? PetState.Action : PetState.Happy;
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
        if (State == PetState.Drag)
        {
            return;
        }

        ClampHorizontal(monitor);
        double minY = monitor.WorkArea.Top + GetScaledHalfHeight(monitor.DpiScale);
        if (_settings.MovementMode == MovementMode.FreeRoam && _settings.EnableGravity && State != PetState.Fall)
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

    private void ChooseNextAutonomousState(MonitorDescriptor monitor)
    {
        if (_settings.MovementMode == MovementMode.Pinned)
        {
            double rollPinned = _random.NextDouble();
            if (_settings.AllowIdleActions && rollPinned < 0.25 && _manifest.Animations.ContainsKey("action"))
            {
                EnterState(PetState.Action);
            }
            else if (rollPinned < 0.65)
            {
                EnterState(PetState.Sit);
            }
            else
            {
                EnterState(PetState.Idle);
            }
            return;
        }

        double roll = _random.NextDouble();
        if (roll < 0.50)
        {
            double margin = GetScaledHalfWidth(monitor.DpiScale) + (16.0 * monitor.DpiScale);
            double minX = monitor.WorkArea.Left + margin;
            double maxX = Math.Max(minX, monitor.WorkArea.Right - margin);
            double span = maxX - minX;
            _walkTargetX = span > 20 ? minX + (_random.NextDouble() * span) : minX;
            if (Math.Abs(_walkTargetX - _x) < 40 * monitor.DpiScale && span > 100 * monitor.DpiScale)
            {
                _walkTargetX = _x > (minX + (span * 0.5)) ? minX + (span * 0.2) : maxX - (span * 0.2);
            }
            EnterState(PetState.Walk);
        }
        else if (roll < 0.78)
        {
            EnterState(PetState.Sit);
        }
        else if (_settings.AllowIdleActions && roll < 0.92 && _manifest.Animations.ContainsKey("action"))
        {
            EnterState(PetState.Action);
        }
        else
        {
            EnterState(PetState.Sleep);
        }
    }

    private void EnterState(PetState newState, bool forceRestart = false)
    {
        State = newState;
        _stateTimer = 0;
        _stateDuration = newState switch
        {
            PetState.Idle => 2.5 + (_random.NextDouble() * 3.5),
            PetState.Sit => 4.0 + (_random.NextDouble() * 5.0),
            PetState.Sleep => 9.0 + (_random.NextDouble() * 8.0),
            PetState.Happy => 1.6,
            PetState.Surprised => 1.1,
            PetState.Action => 2.2,
            PetState.Wave => 4.5,
            _ => 8.0
        };

        string clipKey = StateToClipKey(newState);
        _animation.SetClip(_manifest, clipKey, "idle", forceRestart);
    }

    private static string StateToClipKey(PetState state) => state switch
    {
        PetState.Idle => "idle",
        PetState.Walk => "walk",
        PetState.Sit => "sit",
        PetState.Sleep => "sleep",
        PetState.Happy => "happy",
        PetState.Surprised => "surprised",
        PetState.Drag => "drag",
        PetState.Fall => "fall",
        PetState.Action => "action",
        PetState.Wave => "wave",
        _ => "idle"
    };

    private void EnsureOnFloorIfGravity(MonitorDescriptor monitor)
    {
        if (_settings.MovementMode == MovementMode.FreeRoam && _settings.EnableGravity && _y < monitor.WorkArea.Bottom - 2)
        {
            EnterState(PetState.Fall);
        }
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
