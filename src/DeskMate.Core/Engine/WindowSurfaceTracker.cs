using DeskMate.Core.Models;
using DeskMate.Core.Services;

namespace DeskMate.Core.Engine;

/// <summary>
/// Manages window-top perching, horizontal surface bounds resolution, moving window riding, and shake-to-eject physics.
/// </summary>
internal sealed class WindowSurfaceTracker
{
    private nint _attachedHwnd;
    private ScreenRect _attachedBounds;
    private nint _reattachIgnoreHwnd;
    private double _reattachCooldown;
    private int _shakeLastDir;
    private int _shakeReversals;
    private double _shakeResetTimer;

    public nint AttachedWindowHandle => _attachedHwnd;
    public bool IsRidingMovingWindow { get; private set; }

    public void ClearAttachment() => _attachedHwnd = nint.Zero;

    public void Attach(WindowPlatformInfo windowInfo)
    {
        _attachedHwnd = windowInfo.Handle;
        _attachedBounds = windowInfo.Bounds;
        _shakeReversals = 0;
        _shakeLastDir = 0;
        _shakeResetTimer = 0;
    }

    public void TickCooldowns(double dt)
    {
        IsRidingMovingWindow = false;

        if (_reattachCooldown > 0)
        {
            _reattachCooldown = Math.Max(0, _reattachCooldown - dt);
            if (_reattachCooldown <= 0)
            {
                _reattachIgnoreHwnd = nint.Zero;
            }
        }

        if (_shakeResetTimer > 0)
        {
            _shakeResetTimer -= dt;
            if (_shakeResetTimer <= 0)
            {
                _shakeReversals = 0;
                _shakeLastDir = 0;
            }
        }
    }

    public (double Left, double Right, bool IsTaskbar) ResolveHorizontalBounds(
        double x,
        double y,
        double scaledHalfWidth,
        bool perchOnWindows,
        MonitorDescriptor monitor,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        if (y < monitor.WorkArea.Bottom - 6 && perchOnWindows)
        {
            WindowPlatformInfo? found = FindSupportedPlatform(x, y, scaledHalfWidth, perchOnWindows: true, windowPlatforms, windowInfos);
            if (found is WindowPlatformInfo w)
            {
                return (w.Bounds.Left, w.Bounds.Right, false);
            }
        }

        return (monitor.WorkArea.Left, monitor.WorkArea.Right, true);
    }

    public WindowPlatformInfo? FindSupportedPlatform(
        double x,
        double y,
        double margin,
        bool perchOnWindows,
        IReadOnlyList<ScreenRect>? windowPlatforms,
        IReadOnlyList<WindowPlatformInfo>? windowInfos)
    {
        if (!perchOnWindows)
        {
            return null;
        }

        if (_attachedHwnd != nint.Zero &&
            Math.Abs(y - _attachedBounds.Top) <= 6.0 &&
            x >= _attachedBounds.Left + margin - 6 &&
            x <= _attachedBounds.Right - margin + 6)
        {
            return new WindowPlatformInfo(_attachedHwnd, _attachedBounds);
        }

        int count = windowInfos?.Count ?? windowPlatforms?.Count ?? 0;
        for (int i = 0; i < count; i++)
        {
            WindowPlatformInfo info = windowInfos is not null
                ? windowInfos[i]
                : new WindowPlatformInfo(nint.Zero, windowPlatforms![i]);

            if (ShouldIgnoreWindow(info.Handle))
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

    public bool TryFindLandingWindow(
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
        int count = windowInfos?.Count ?? windowPlatforms?.Count ?? 0;
        for (int i = 0; i < count; i++)
        {
            WindowPlatformInfo info = windowInfos is not null
                ? windowInfos[i]
                : new WindowPlatformInfo(nint.Zero, windowPlatforms![i]);

            if (ShouldIgnoreWindow(info.Handle))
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

    public bool UpdateAttachedWindowRider(
        double dt,
        double dpi,
        double margin,
        MonitorDescriptor monitor,
        AppSettings settings,
        PetState state,
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        WindowPlatformInfo? attachedWindowState,
        IRandomSource random,
        ref double x,
        ref double y,
        ref double walkTargetX,
        out double ejectVx,
        out double ejectVy,
        out double ejectAngularVel)
    {
        ejectVx = 0;
        ejectVy = 0;
        ejectAngularVel = 0;

        if (_attachedHwnd == nint.Zero)
        {
            return false;
        }

        if (!settings.PerchOnWindows ||
            settings.MovementMode != MovementMode.FreeRoam ||
            y >= monitor.WorkArea.Bottom - 4 ||
            state is PetState.Drag or PetState.Fall or PetState.Climb)
        {
            _attachedHwnd = nint.Zero;
            return false;
        }

        WindowPlatformInfo? live = ResolveLiveWindowState(windowInfos, attachedWindowState);
        if (live is null)
        {
            return false;
        }

        ScreenRect newRect = live.Value.Bounds;
        double winDx = newRect.Left - _attachedBounds.Left;
        double winDy = newRect.Top - _attachedBounds.Top;
        _attachedBounds = newRect;

        if (Math.Abs(winDx) < 0.01 && Math.Abs(winDy) < 0.01)
        {
            return false;
        }

        IsRidingMovingWindow = true;
        x += winDx;
        y = newRect.Top;
        if (state == PetState.Walk)
        {
            walkTargetX += winDx;
        }

        double minWinX = newRect.Left + margin;
        double maxWinX = newRect.Right - margin;
        x = PetMotionMath.ClampCenter(x, minWinX, maxWinX);
        x = PetMotionMath.ClampCenter(x, monitor.WorkArea.Left + margin, monitor.WorkArea.Right - margin);

        if (dt > 0.002 && settings.EnableGravity && settings.EnableThrowBounce)
        {
            double winVx = winDx / dt;
            double winVy = winDy / dt;
            double absVx = Math.Abs(winVx);

            if (absVx >= 650.0 * dpi)
            {
                int dir = Math.Sign(winVx);
                if (_shakeLastDir != 0 && dir != _shakeLastDir)
                {
                    _shakeReversals++;
                }
                _shakeLastDir = dir;
                _shakeResetTimer = 0.42;
            }

            bool violentVerticalSnap = Math.Abs(winVy) >= 1150.0 * dpi;
            if (_shakeReversals >= 2 || violentVerticalSnap)
            {
                _reattachIgnoreHwnd = _attachedHwnd;
                _reattachCooldown = 0.55;
                _attachedHwnd = nint.Zero;
                _shakeReversals = 0;
                _shakeLastDir = 0;

                ejectVx = (winVx * 0.72) + ((random.NextDouble() - 0.5) * 380.0 * dpi);
                ejectVy = -Math.Clamp(440.0 * dpi + (absVx * 0.35), 440.0 * dpi, 1150.0 * dpi);
                ejectAngularVel = Math.Sign(Math.Abs(ejectVx) > 20 ? ejectVx : 1) * Math.Clamp(Math.Abs(ejectVx) / (145.0 * dpi), 5.0, 19.0);
                return true;
            }
        }

        return false;
    }

    private bool ShouldIgnoreWindow(nint hwnd) =>
        hwnd != nint.Zero && hwnd == _reattachIgnoreHwnd && _reattachCooldown > 0;

    private WindowPlatformInfo? ResolveLiveWindowState(
        IReadOnlyList<WindowPlatformInfo>? windowInfos,
        WindowPlatformInfo? attachedWindowState)
    {
        if (attachedWindowState is WindowPlatformInfo explicitState)
        {
            if (explicitState.Handle != _attachedHwnd)
            {
                _attachedHwnd = nint.Zero;
                return null;
            }
            return explicitState;
        }

        if (windowInfos is not null)
        {
            for (int i = 0; i < windowInfos.Count; i++)
            {
                if (windowInfos[i].Handle == _attachedHwnd)
                {
                    return windowInfos[i];
                }
            }

            _attachedHwnd = nint.Zero;
            return null;
        }

        return null;
    }
}
