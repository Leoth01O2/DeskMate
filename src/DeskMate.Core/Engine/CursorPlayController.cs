using DeskMate.Core.Models;
using DeskMate.Core.Services;

namespace DeskMate.Core.Engine;

/// <summary>
/// Internal simulation bridge exposing controlled pet kinematics and transitions to <see cref="CursorPlayController"/>.
/// </summary>
internal interface IPetMotionHost
{
    double X { get; set; }
    double Y { get; set; }
    double Vx { get; set; }
    double Vy { get; set; }
    double RotationRad { get; set; }
    double AngularVelRad { get; set; }
    double WalkTargetX { get; set; }
    bool FacingRight { get; set; }
    bool IsSlidingOnSurface { get; set; }
    int BounceCountThisFall { get; set; }
    PetState State { get; }
    bool SupportsSpecialClips { get; }
    CharacterManifest Manifest { get; }
    AppSettings Settings { get; }

    double GetScaledHalfWidth(double dpi);
    void ClearAttachedWindow();
    (double Left, double Right, bool IsTaskbar) ResolveSurfaceHorizontalBounds(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos);
    void EnsureOnSurfaceIfGravity(
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos);
    void StepFallAndBounce(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos);
    void EnterState(PetState newState, bool forceRestart = false);
    void SetStateWithoutClipReset(PetState newState);
    void SetWalkClip();
    void RaiseInteraction(DialogueCategory category);
}

/// <summary>
/// Encapsulates all interactive cursor behaviors: fast-swipe dodge, long-range sprint chase,
/// high-altitude leap catch, two-handed Carry, momentum ShoveSlide, and parabolic ThrowArc.
/// </summary>
internal sealed class CursorPlayController(IRandomSource random)
{
    private const double WindupDurationSec = 0.28;
    private const double SafeWorkAreaPadDip = 24.0;

    private bool _grabActive;
    private bool _grabInMidAir;
    private bool _leapingToCatch;
    private bool _launchActive;
    private double _grabElapsed;
    private double _grabDuration;
    private double _grabCooldown;
    private double _grabStartY;
    private double _grabLatchOffsetX;
    private double _grabTargetX;
    private double _grabDirection;
    private double _launchElapsed;
    private double _launchDuration;
    private double _launchX;
    private double _launchY;
    private double _cursorVx;
    private double _cursorVy;
    private double _hoverStillSec;
    private double _anywhereStillSec;
    private double _stillRefX;
    private double _stillRefY;

    public bool IsChasingCursor { get; private set; }
    public bool IsApproachMode { get; private set; }
    public double ChaseElapsed { get; private set; }
    public double ChaseCooldown { get; private set; }
    public double DodgeCooldown { get; private set; }
    public double GrabCooldown => _grabCooldown;
    public bool IsControllingCursor => _grabActive;
    public bool IsGrabInMidAir => _grabInMidAir;
    public bool IsLeapingToCatch => _leapingToCatch;
    public CursorInteractionStyle ActiveStyle { get; private set; } = CursorInteractionStyle.None;
    public (double X, double Y)? DesiredCursorPosition { get; private set; }

    public double AnimationSpeedMultiplier(PetState currentState, bool usingRunClip = false)
    {
        if (_grabActive && !_grabInMidAir && !_launchActive && currentState == PetState.Walk)
        {
            if (usingRunClip)
            {
                return ActiveStyle == CursorInteractionStyle.Carry ? 1.15 : 1.28;
            }

            return ActiveStyle == CursorInteractionStyle.Carry ? 2.15 : 2.60;
        }

        if (IsChasingCursor && currentState == PetState.Walk)
        {
            if (usingRunClip)
            {
                return IsApproachMode ? 1.28 : 1.08;
            }

            return IsApproachMode ? 2.40 : 1.85;
        }

        return 1.0;
    }

    public void TickCooldowns(double dt)
    {
        if (ChaseCooldown > 0) ChaseCooldown = Math.Max(0, ChaseCooldown - dt);
        if (DodgeCooldown > 0) DodgeCooldown = Math.Max(0, DodgeCooldown - dt);
        if (_grabCooldown > 0) _grabCooldown = Math.Max(0, _grabCooldown - dt);
    }

    public void AdvanceChaseTimer(double dt) => ChaseElapsed += dt;

    public void ClearChase()
    {
        IsChasingCursor = false;
        IsApproachMode = false;
    }

    public void ClearLeap() => _leapingToCatch = false;

    public void BeginAutonomousChase(double targetX, bool approachToGrab, IPetMotionHost host)
    {
        host.WalkTargetX = targetX;
        IsChasingCursor = true;
        IsApproachMode = approachToGrab;
        ChaseElapsed = 0;
        ChaseCooldown = approachToGrab ? 8.5 : 14.0;
    }

    public void CancelGrab(double cooldownSec)
    {
        _grabActive = false;
        ActiveStyle = CursorInteractionStyle.None;
        _grabInMidAir = false;
        _leapingToCatch = false;
        _launchActive = false;
        _launchElapsed = 0;
        _grabElapsed = 0;
        _hoverStillSec = 0;
        _anywhereStillSec = 0;
        DesiredCursorPosition = null;
        if (double.IsFinite(cooldownSec) && cooldownSec > _grabCooldown)
        {
            _grabCooldown = cooldownSec;
        }
    }

    public bool TryHandleFastDodge(
        IPetMotionHost host,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor)
    {
        AppSettings settings = host.Settings;
        if (!settings.EnableCursorPlay ||
            settings.MovementMode != MovementMode.FreeRoam ||
            DodgeCooldown > 0 ||
            IsChasingCursor ||
            _leapingToCatch ||
            _grabActive ||
            cursor is not { IsValid: true } c)
        {
            return false;
        }

        if (host.State is not (PetState.Idle or PetState.Sit or PetState.Walk or PetState.Action))
        {
            return false;
        }

        if (c.SpeedPxPerSec < 1650.0 * dpi)
        {
            return false;
        }

        double spriteTop = host.Y - (host.Manifest.FrameHeight * settings.Scale * dpi * host.Manifest.Anchor.Y);
        double proximityX = Math.Max(42.0 * dpi, margin * 1.45);
        if (Math.Abs(c.X - host.X) > proximityX || c.Y > host.Y + (12.0 * dpi) || c.Y < spriteTop)
        {
            return false;
        }

        DodgeCooldown = 4.5;
        double awayDir = c.X <= host.X ? 1.0 : -1.0;

        (double surfLeft, double surfRight, _) = host.ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
        double minX = surfLeft + margin;
        double maxX = Math.Max(minX, surfRight - margin);
        if ((awayDir < 0 && host.X - (75.0 * dpi) < minX) || (awayDir > 0 && host.X + (75.0 * dpi) > maxX))
        {
            awayDir = -awayDir;
        }

        host.FacingRight = awayDir < 0;

        if (settings.EnableGravity)
        {
            host.Vx = awayDir * 420.0 * dpi;
            host.Vy = -280.0 * dpi;
            host.AngularVelRad = awayDir * 2.4;
            host.EnterState(PetState.Fall, forceRestart: true);
        }
        else
        {
            host.X = PetMotionMath.ClampCenter(host.X + (awayDir * 68.0 * dpi), minX, maxX);
            host.EnterState(PetState.Surprised, forceRestart: true);
        }

        host.RaiseInteraction(DialogueCategory.Click);
        return true;
    }

    public bool CanStartGrab(IPetMotionHost host, CursorSnapshot? cursor, double dpi, bool allowHighAltitude = false)
    {
        AppSettings settings = host.Settings;
        if (!settings.EnableCursorControl ||
            settings.ClickThrough ||
            settings.MovementMode != MovementMode.FreeRoam ||
            _grabActive ||
            _leapingToCatch ||
            _grabCooldown > 0 ||
            cursor is not { IsValid: true } c ||
            c.AnyButtonDown ||
            !HasWalkAnimation(host.Manifest))
        {
            return false;
        }

        double maxHoriz = Math.Max(115.0 * dpi, host.GetScaledHalfWidth(dpi) * 2.2);
        return (allowHighAltitude || c.Y <= host.Y + (18.0 * dpi)) && Math.Abs(c.X - host.X) <= maxHoriz;
    }

    public void TryStartHoverGrab(
        IPetMotionHost host,
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor,
        bool allowCursorControl)
    {
        AppSettings settings = host.Settings;
        if (!allowCursorControl ||
            !settings.EnableCursorControl ||
            settings.ClickThrough ||
            settings.MovementMode != MovementMode.FreeRoam ||
            _grabCooldown > 0 ||
            IsChasingCursor ||
            _leapingToCatch ||
            host.State is not (PetState.Idle or PetState.Sit or PetState.Happy or PetState.Action) ||
            cursor is not { IsValid: true } c ||
            c.AnyButtonDown ||
            !HasWalkAnimation(host.Manifest))
        {
            ResetHoverTimers();
            return;
        }

        if (!monitor.WorkArea.Contains((int)Math.Round(c.X), (int)Math.Round(c.Y)))
        {
            ResetHoverTimers();
            return;
        }

        if (c.SpeedPxPerSec > 120.0 * dpi || PetMotionMath.Hypot(c.X - _stillRefX, c.Y - _stillRefY) > 16.0 * dpi)
        {
            ResetHoverTimers();
            _stillRefX = c.X;
            _stillRefY = c.Y;
            return;
        }

        double spriteTop = host.Y - (host.Manifest.FrameHeight * settings.Scale * dpi * host.Manifest.Anchor.Y);
        double reachX = Math.Max(110.0 * dpi, margin * 2.1);
        bool inVerticalBodyBand = c.Y >= spriteTop - (75.0 * dpi) && c.Y <= host.Y + (18.0 * dpi);
        bool inCloseBox = Math.Abs(c.X - host.X) <= reachX && inVerticalBodyBand;

        if (inCloseBox)
        {
            _hoverStillSec += dt;
            _anywhereStillSec += dt;
            if (_hoverStillSec >= 0.60)
            {
                ResetHoverTimers();
                if (Math.Abs(c.X - host.X) <= 44.0 * dpi)
                {
                    StartGrab(host, c, dpi, monitor, windowPlatforms, windowInfos);
                }
                else
                {
                    StartSprintApproach(host, c, margin, monitor, windowPlatforms, windowInfos);
                }
            }
            return;
        }

        _hoverStillSec = 0;
        _anywhereStillSec += dt;
        if (_anywhereStillSec >= 1.35)
        {
            _anywhereStillSec = 0;
            if (Math.Abs(c.X - host.X) <= 44.0 * dpi && c.Y < spriteTop - (65.0 * dpi) && settings.EnableGravity)
            {
                StartLeap(host, c, dpi);
            }
            else
            {
                StartSprintApproach(host, c, margin, monitor, windowPlatforms, windowInfos);
            }
        }
    }

    public void StartSprintApproach(
        IPetMotionHost host,
        CursorSnapshot c,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        (double surfLeft, double surfRight, _) = host.ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
        double minWalkX = surfLeft + margin;
        double maxWalkX = Math.Max(minWalkX, surfRight - margin);
        host.WalkTargetX = PetMotionMath.ClampCenter(c.X, minWalkX, maxWalkX);
        IsChasingCursor = true;
        IsApproachMode = true;
        ChaseElapsed = 0;
        ChaseCooldown = 7.5;
        host.FacingRight = host.WalkTargetX >= host.X;
        host.EnterState(PetState.Walk, forceRestart: true);
    }

    public void StartLeap(IPetMotionHost host, CursorSnapshot c, double dpi, double gravityDipPerSec2 = 1750.0)
    {
        double chestY = host.Y - (host.Manifest.FrameHeight * host.Settings.Scale * dpi * 0.45);
        double climbNeeded = Math.Max(60.0 * dpi, chestY - c.Y);
        double gravityPx = gravityDipPerSec2 * dpi;
        double vY = -Math.Clamp(Math.Sqrt(2.0 * gravityPx * (climbNeeded + (55.0 * dpi))), 460.0 * dpi, 1850.0 * dpi);
        double tApex = Math.Abs(vY) / gravityPx;
        double vX = Math.Clamp((c.X - host.X) / Math.Max(0.22, tApex), -360.0 * dpi, 360.0 * dpi);

        host.ClearAttachedWindow();
        host.Vx = vX;
        host.Vy = vY;
        host.RotationRad = 0;
        host.AngularVelRad = 0;
        host.IsSlidingOnSurface = false;
        host.BounceCountThisFall = 0;
        _leapingToCatch = true;
        host.FacingRight = c.X >= host.X;
        host.EnterState(PetState.Fall, forceRestart: true);
    }

    public void TryCatchDuringLeap(
        IPetMotionHost host,
        double dt,
        double dpi,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor,
        bool allowCursorControl)
    {
        if (!_leapingToCatch ||
            !allowCursorControl ||
            !host.Settings.EnableCursorControl ||
            host.Settings.ClickThrough ||
            host.Settings.MovementMode != MovementMode.FreeRoam ||
            cursor is not { IsValid: true } c ||
            c.AnyButtonDown ||
            host.State != PetState.Fall)
        {
            _leapingToCatch = false;
            return;
        }

        double steerVx = Math.Clamp((c.X - host.X) * 3.0, -340.0 * dpi, 340.0 * dpi);
        host.Vx += (steerVx - host.Vx) * Math.Min(1.0, dt * 6.0);
        host.FacingRight = host.Vx >= 0;

        double chestY = host.Y - (host.Manifest.FrameHeight * host.Settings.Scale * dpi * 0.45);
        bool withinCatchZone = Math.Abs(c.X - host.X) <= 68.0 * dpi && Math.Abs(c.Y - chestY) <= 68.0 * dpi;
        bool apexCatch = host.Vy >= 0 && Math.Abs(c.X - host.X) <= 78.0 * dpi && host.Y < monitor.WorkArea.Bottom - (32.0 * dpi) && c.Y <= host.Y;

        if (withinCatchZone || apexCatch)
        {
            _leapingToCatch = false;
            StartGrab(host, c, dpi, monitor, windowPlatforms, windowInfos, caughtInMidAir: true);
        }
    }

    public void StartGrab(
        IPetMotionHost host,
        CursorSnapshot c,
        double dpi,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        bool caughtInMidAir = false,
        CursorInteractionStyle? styleOverride = null)
    {
        CursorInteractionStyle style = styleOverride ?? PickInteractionStyle();
        (double minSafeX, double maxSafeX) = ResolveGrabHorizontalBounds(host, dpi, monitor, windowPlatforms, windowInfos);

        double dir = (host.X - minSafeX) <= (maxSafeX - host.X) ? 1.0 : -1.0;
        double travelDip = style == CursorInteractionStyle.Carry ? 540.0 : 120.0;
        double targetX = PetMotionMath.ClampCenter(host.X + (dir * travelDip * dpi), minSafeX, maxSafeX);
        if (Math.Abs(targetX - host.X) < 40.0 * dpi && (maxSafeX - minSafeX) >= 40.0 * dpi)
        {
            dir = -dir;
            targetX = PetMotionMath.ClampCenter(host.X + (dir * travelDip * dpi), minSafeX, maxSafeX);
        }

        (double minCurX, double maxCurX, double minCurY, double maxCurY) = ComputeCursorWorkBounds(monitor, dpi);

        _grabActive = true;
        ActiveStyle = style;
        _grabInMidAir = caughtInMidAir;
        _leapingToCatch = false;
        _launchActive = false;
        _launchElapsed = 0;
        _grabElapsed = 0;
        _grabDuration = style == CursorInteractionStyle.Carry ? 2.45 : 1.75;
        _grabDirection = dir;
        _grabTargetX = targetX;
        _grabStartY = PetMotionMath.ClampCenter(c.Y, minCurY, maxCurY);
        _grabLatchOffsetX = Math.Clamp(c.X - host.X, -44.0 * dpi, 44.0 * dpi);
        DesiredCursorPosition = (PetMotionMath.ClampCenter(c.X, minCurX, maxCurX), _grabStartY);
        host.WalkTargetX = targetX;
        host.FacingRight = dir > 0;

        if (caughtInMidAir)
        {
            host.Vx = Math.Clamp(host.Vx * 0.4, -120.0 * dpi, 120.0 * dpi);
            host.RotationRad = 0;
            host.AngularVelRad = 0;
            host.SetStateWithoutClipReset(PetState.Fall);
        }
        else
        {
            host.EnterState(PetState.Walk, forceRestart: true);
            host.SetWalkClip();
        }

        host.RaiseInteraction(DialogueCategory.Click);
    }

    public bool StepActiveGrab(
        IPetMotionHost host,
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot? cursor,
        bool allowCursorControl)
    {
        AppSettings settings = host.Settings;
        if (cursor is not { IsValid: true } c ||
            c.AnyButtonDown ||
            !allowCursorControl ||
            !settings.EnableCursorControl ||
            settings.ClickThrough ||
            settings.MovementMode != MovementMode.FreeRoam ||
            host.State is PetState.Drag or PetState.Climb ||
            (!_grabInMidAir && !_launchActive && host.State == PetState.Fall))
        {
            CancelGrab(cooldownSec: 5.0);
            return false;
        }

        if (c.UserExternalDeltaPx > 8.5 * dpi)
        {
            bool wasInFlight = _launchActive;
            double awayDir = c.X >= host.X ? -1.0 : 1.0;
            CancelGrab(cooldownSec: 14.0);
            host.FacingRight = awayDir < 0;
            if (!wasInFlight && settings.EnableGravity)
            {
                host.Vx = awayDir * 360.0 * dpi;
                host.Vy = -250.0 * dpi;
                host.AngularVelRad = awayDir * 4.5;
                host.EnterState(PetState.Fall, forceRestart: true);
            }
            else
            {
                host.EnterState(PetState.Surprised, forceRestart: true);
            }

            host.RaiseInteraction(DialogueCategory.Click);
            return true;
        }

        if (_launchActive)
        {
            StepLaunchPhysics(host, dt, dpi, margin, monitor, windowPlatforms, windowInfos);
            return true;
        }

        if (_grabInMidAir)
        {
            return StepMidAirCatchCarry(host, dt, dpi, margin, monitor, windowPlatforms, windowInfos, c);
        }

        _grabElapsed += dt;

        (double surfLeft, double surfRight, _) = host.ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
        double minWalkX = surfLeft + margin;
        double maxWalkX = Math.Max(minWalkX, surfRight - margin);
        double clampedTarget = PetMotionMath.ClampCenter(_grabTargetX, minWalkX, maxWalkX);

        double speedPx = (ActiveStyle == CursorInteractionStyle.Carry ? 2.15 : 2.60) * settings.WalkSpeedDipPerSec * dpi;
        double diff = clampedTarget - host.X;
        double stepDist = speedPx * dt;

        if (Math.Abs(diff) <= Math.Max(4.0, stepDist) || _grabElapsed >= _grabDuration)
        {
            if (Math.Abs(diff) <= Math.Max(4.0, stepDist))
            {
                host.X = clampedTarget;
            }

            if (ActiveStyle != CursorInteractionStyle.Carry)
            {
                (double minCurX, double maxCurX, double minCurY, double maxCurY) = ComputeCursorWorkBounds(monitor, dpi);
                double chestFallbackY = host.Y - (host.Manifest.FrameHeight * settings.Scale * dpi * 0.45);
                double launchX = PetMotionMath.ClampCenter(host.X + (_grabDirection * Math.Max(22.0 * dpi, margin * 0.62)), minCurX, maxCurX);
                double launchY = PetMotionMath.ClampCenter(chestFallbackY, minCurY, maxCurY);
                BeginLaunch(host, dpi, monitor, launchX, launchY);
                return true;
            }

            host.Vx = 0;
            CancelGrab(cooldownSec: 7.0);
            PetState finishState = host.SupportsSpecialClips && random.NextDouble() < 0.45 ? PetState.Action : PetState.Happy;
            host.EnterState(finishState, forceRestart: true);
            return true;
        }

        host.FacingRight = diff > 0;
        host.SetWalkClip();
        host.Vx = host.FacingRight ? speedPx : -speedPx;
        host.X = PetMotionMath.ClampCenter(host.X + (host.Vx * dt), minWalkX, maxWalkX);
        host.EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);

        if (!_grabActive)
        {
            return true;
        }

        if (host.State == PetState.Fall)
        {
            _grabInMidAir = true;
            return true;
        }

        double targetLeadOffset = _grabDirection * Math.Max(22.0 * dpi, margin * 0.62);
        double blendX = Math.Clamp(_grabElapsed / 0.16, 0.0, 1.0);
        double smoothOffsetX = _grabLatchOffsetX + ((targetLeadOffset - _grabLatchOffsetX) * blendX);

        double chestY = host.Y - (host.Manifest.FrameHeight * settings.Scale * dpi * 0.45);
        double blendY = Math.Clamp(_grabElapsed / 0.18, 0.0, 1.0);
        double grabY = _grabStartY + ((chestY - _grabStartY) * blendY);

        (double cxMin, double cxMax, double cyMin, double cyMax) = ComputeCursorWorkBounds(monitor, dpi);
        double safeCurX = PetMotionMath.ClampCenter(host.X + smoothOffsetX, cxMin, cxMax);
        double safeCurY = PetMotionMath.ClampCenter(grabY, cyMin, cyMax);

        if (ActiveStyle != CursorInteractionStyle.Carry && _grabElapsed >= WindupDurationSec)
        {
            BeginLaunch(host, dpi, monitor, safeCurX, safeCurY);
            return true;
        }

        DesiredCursorPosition = (safeCurX, safeCurY);
        return true;
    }

    private bool StepMidAirCatchCarry(
        IPetMotionHost host,
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        CursorSnapshot c)
    {
        host.StepFallAndBounce(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
        if (host.State != PetState.Fall)
        {
            _grabInMidAir = false;
            _grabElapsed = 0;
            (double landMinX, double landMaxX) = ResolveGrabHorizontalBounds(host, dpi, monitor, windowPlatforms, windowInfos);
            double dir = (host.X - landMinX) <= (landMaxX - host.X) ? 1.0 : -1.0;
            double travelDip = ActiveStyle == CursorInteractionStyle.Carry ? 540.0 : 120.0;
            _grabDirection = dir;
            _grabTargetX = PetMotionMath.ClampCenter(host.X + (dir * travelDip * dpi), landMinX, landMaxX);
            _grabStartY = DesiredCursorPosition?.Y ?? c.Y;
            _grabLatchOffsetX = Math.Clamp((DesiredCursorPosition?.X ?? c.X) - host.X, -44.0 * dpi, 44.0 * dpi);
            host.FacingRight = dir > 0;
            host.EnterState(PetState.Walk, forceRestart: true);
            host.SetWalkClip();
        }
        else
        {
            (double cxMin, double cxMax, double cyMin, double cyMax) = ComputeCursorWorkBounds(monitor, dpi);
            double airChestY = host.Y - (host.Manifest.FrameHeight * host.Settings.Scale * dpi * 0.45);
            DesiredCursorPosition = (
                PetMotionMath.ClampCenter(host.X + (_grabDirection * 18.0 * dpi), cxMin, cxMax),
                PetMotionMath.ClampCenter(airChestY, cyMin, cyMax));
        }

        return true;
    }

    private void BeginLaunch(IPetMotionHost host, double dpi, MonitorDescriptor monitor, double launchX, double launchY)
    {
        (double minX, double maxX, double minY, double maxY) = ComputeCursorWorkBounds(monitor, dpi);

        _launchActive = true;
        _launchElapsed = 0;
        _launchX = PetMotionMath.ClampCenter(launchX, minX, maxX);
        _launchY = PetMotionMath.ClampCenter(launchY, minY, maxY);

        if (ActiveStyle == CursorInteractionStyle.ThrowArc)
        {
            _cursorVx = _grabDirection * 1260.0 * dpi;
            _cursorVy = -780.0 * dpi;
            _launchDuration = 1.35;
        }
        else
        {
            _cursorVx = _grabDirection * 1140.0 * dpi;
            _cursorVy = 0;
            _launchDuration = 1.05;
        }

        host.Vx = 0;
        host.FacingRight = _grabDirection > 0;
        PetState watchState = ActiveStyle == CursorInteractionStyle.ThrowArc && host.SupportsSpecialClips
            ? PetState.Action
            : (host.SupportsSpecialClips && random.NextDouble() < 0.40 ? PetState.Action : PetState.Happy);
        host.EnterState(watchState, forceRestart: true);
        DesiredCursorPosition = (_launchX, _launchY);
    }

    private void StepLaunchPhysics(
        IPetMotionHost host,
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        _launchElapsed += dt;
        host.EnsureOnSurfaceIfGravity(monitor, windowPlatforms, windowInfos);
        if (host.State == PetState.Fall)
        {
            host.StepFallAndBounce(dt, dpi, margin, monitor, windowPlatforms, windowInfos);
        }

        (double minX, double maxX, double minY, double maxY) = ComputeCursorWorkBounds(monitor, dpi);

        if (ActiveStyle == CursorInteractionStyle.ThrowArc)
        {
            _cursorVy += 1600.0 * dpi * dt;
            _cursorVx *= Math.Exp(-0.45 * dt);
            _launchX += _cursorVx * dt;
            _launchY += _cursorVy * dt;

            if (_launchX < minX)
            {
                _launchX = minX;
                _cursorVx = Math.Abs(_cursorVx) * 0.72;
            }
            else if (_launchX > maxX)
            {
                _launchX = maxX;
                _cursorVx = -Math.Abs(_cursorVx) * 0.72;
            }

            if (_launchY < minY)
            {
                _launchY = minY;
                _cursorVy = Math.Abs(_cursorVy) * 0.65;
            }
            else if (_launchY > maxY)
            {
                _launchY = maxY;
                _cursorVy = -Math.Abs(_cursorVy) * 0.60;
                _cursorVx *= 0.82;
            }
        }
        else
        {
            _cursorVx *= Math.Exp(-2.25 * dt);
            _launchX += _cursorVx * dt;
            if (_launchX < minX)
            {
                _launchX = minX;
                _cursorVx = Math.Abs(_cursorVx) * 0.58;
            }
            else if (_launchX > maxX)
            {
                _launchX = maxX;
                _cursorVx = -Math.Abs(_cursorVx) * 0.58;
            }
        }

        DesiredCursorPosition = (
            PetMotionMath.ClampCenter(_launchX, minX, maxX),
            PetMotionMath.ClampCenter(_launchY, minY, maxY));
        host.FacingRight = _launchX >= host.X;

        bool settledSlide = ActiveStyle == CursorInteractionStyle.ShoveSlide &&
                            _launchElapsed >= 0.35 &&
                            Math.Abs(_cursorVx) <= 28.0 * dpi;

        if (settledSlide || _launchElapsed >= _launchDuration)
        {
            CancelGrab(cooldownSec: 7.0);
            if (host.State != PetState.Fall)
            {
                host.EnterState(PetState.Idle);
            }
        }
    }

    private CursorInteractionStyle PickInteractionStyle()
    {
        double roll = random.NextDouble();
        if (roll < 0.34)
        {
            return CursorInteractionStyle.ThrowArc;
        }

        return roll < 0.67 ? CursorInteractionStyle.ShoveSlide : CursorInteractionStyle.Carry;
    }

    private static (double MinSafeX, double MaxSafeX) ResolveGrabHorizontalBounds(
        IPetMotionHost host,
        double dpi,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        (double surfLeft, double surfRight, bool isTaskbar) = host.ResolveSurfaceHorizontalBounds(monitor, windowPlatforms, windowInfos);
        double margin = host.GetScaledHalfWidth(dpi);
        if (!isTaskbar)
        {
            double winMin = surfLeft + margin;
            double winMax = Math.Max(winMin, surfRight - margin);
            return (winMin, winMax);
        }

        double minSafeX = Math.Max(monitor.WorkArea.Left + (72.0 * dpi), surfLeft + margin);
        double maxSafeX = Math.Max(minSafeX, Math.Min(monitor.WorkArea.Right - (72.0 * dpi), surfRight - margin));
        return (minSafeX, maxSafeX);
    }

    private static (double MinX, double MaxX, double MinY, double MaxY) ComputeCursorWorkBounds(MonitorDescriptor monitor, double dpi)
    {
        double pad = SafeWorkAreaPadDip * dpi;
        double minX = monitor.WorkArea.Left + pad;
        double maxX = monitor.WorkArea.Right - pad;
        double minY = monitor.WorkArea.Top + pad;
        double maxY = monitor.WorkArea.Bottom - pad;

        if (minX > maxX)
        {
            double midX = (monitor.WorkArea.Left + monitor.WorkArea.Right) * 0.5;
            minX = midX;
            maxX = midX;
        }

        if (minY > maxY)
        {
            double midY = (monitor.WorkArea.Top + monitor.WorkArea.Bottom) * 0.5;
            minY = midY;
            maxY = midY;
        }

        return (minX, maxX, minY, maxY);
    }

    private void ResetHoverTimers()
    {
        _hoverStillSec = 0;
        _anywhereStillSec = 0;
    }

    private static bool HasWalkAnimation(CharacterManifest manifest) =>
        manifest.Animations.ContainsKey("walk") || manifest.Animations.ContainsKey("walkLeft");
}
