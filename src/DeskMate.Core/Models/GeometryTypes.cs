namespace DeskMate.Core.Models;

/// <summary>
/// Axis-aligned rectangle in physical screen pixels.
/// </summary>
/// <param name="Left">Left edge in pixels.</param>
/// <param name="Top">Top edge in pixels.</param>
/// <param name="Right">Right edge (exclusive) in pixels.</param>
/// <param name="Bottom">Bottom edge (exclusive) in pixels.</param>
public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    /// <summary>Width in pixels.</summary>
    public int Width => Math.Max(0, Right - Left);

    /// <summary>Height in pixels.</summary>
    public int Height => Math.Max(0, Bottom - Top);

    /// <summary>Determines whether the given physical coordinate is inside this rectangle.</summary>
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>
/// Snapshot of a physical monitor's geometry and DPI scaling factor.
/// </summary>
/// <param name="DeviceName">OS device identifier.</param>
/// <param name="Bounds">Full monitor bounds in physical pixels.</param>
/// <param name="WorkArea">Usable desktop work area excluding docked taskbars.</param>
/// <param name="DpiScale">Monitor DPI scale factor (e.g. 1.0 for 96 DPI, 1.5 for 144 DPI).</param>
/// <param name="IsPrimary">Whether this is the primary display.</param>
public sealed record MonitorDescriptor(
    string DeviceName,
    ScreenRect Bounds,
    ScreenRect WorkArea,
    double DpiScale,
    bool IsPrimary);

/// <summary>
/// Normalized anchor point within a sprite frame where (0.5, 1.0) is bottom-center.
/// </summary>
/// <param name="X">Horizontal anchor ratio [0..1].</param>
/// <param name="Y">Vertical anchor ratio [0..1].</param>
public readonly record struct AnchorPoint(double X, double Y);

/// <summary>
/// Runtime pose produced by the simulation each tick.
/// </summary>
public readonly record struct PetPose(
    double BottomCenterX,
    double BottomCenterY,
    bool FacingRight,
    PetState State,
    string ClipKey,
    int FrameIndex,
    int FrameRow,
    int FrameColumn,
    string SheetPath,
    double RotationRadians = 0.0,
    double ScaleX = 1.0,
    double ScaleY = 1.0);

/// <summary>
/// Visible top-level application window surface tracked for perching and Window Rider motion.
/// </summary>
public readonly record struct WindowPlatformInfo(nint Handle, ScreenRect Bounds);

/// <summary>
/// Cursor snapshot in physical screen coordinates used for cursor chase, dodge, and interactive push/tug.
/// </summary>
public readonly record struct CursorSnapshot(
    double X,
    double Y,
    double SpeedPxPerSec,
    bool IsValid = true,
    bool AnyButtonDown = false,
    double UserExternalDeltaPx = 0.0);
