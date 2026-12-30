using System.Runtime.InteropServices;
using DeskMate.Platform.Windows.Native;

namespace DeskMate.Platform.Windows.Rendering;

/// <summary>
/// Pure Win32 WS_EX_LAYERED topmost non-activating sprite window with per-pixel alpha hit-testing.
/// </summary>
public sealed unsafe class LayeredSpriteWindow : IDisposable
{
    private const byte AlphaHitThreshold = 16;
    private const int DragThresholdPhysicalPx = 6;
    private static readonly string WindowClassName = "DeskMateLayeredPetWindow";
    private static bool _classRegistered;
    private static WndProcDelegate? _staticWndProcRef;
    private static readonly Dictionary<nint, LayeredSpriteWindow> InstancesByHwnd = [];

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly PersistentDibSurface _surface = new();
    private nint _hwnd;
    private int _windowLeft;
    private int _windowTop;
    private bool _isVisible = true;
    private bool _clickThrough;
    private bool _isMouseDown;
    private bool _isDragging;
    private int _mouseDownX;
    private int _mouseDownY;
    private bool _disposed;

    /// <summary>Native HWND handle.</summary>
    public nint Handle => _hwnd;

    /// <summary>Fired when the user clicks the opaque sprite without dragging.</summary>
    public event Action? Clicked;

    /// <summary>Fired when the user double-clicks the opaque sprite.</summary>
    public event Action? DoubleClicked;

    /// <summary>Fired when the user right-clicks the opaque sprite (physical screen X, Y).</summary>
    public event Action<int, int>? RightClicked;

    /// <summary>Fired when a drag starts (physical screen X, Y).</summary>
    public event Action<int, int>? DragStarted;

    /// <summary>Fired while dragging (physical screen X, Y).</summary>
    public event Action<int, int>? DragMoved;

    /// <summary>Fired when drag finishes.</summary>
    public event Action? DragEnded;

    /// <summary>Fired when hovering over opaque pixels (physical screen X, Y).</summary>
    public event Action<int, int>? HoverMoved;

    /// <summary>Fired when Windows changes the monitor DPI for this window.</summary>
    public event Action<double>? DpiChanged;

    /// <summary>Fired when display geometry or work area changes.</summary>
    public event Action? DisplayEnvironmentChanged;

    /// <summary>Creates the native layered window immediately on the calling UI thread.</summary>
    public LayeredSpriteWindow()
    {
        EnsureClassRegistered();

        int exStyle = Win32Native.WS_EX_LAYERED
                    | Win32Native.WS_EX_TOPMOST
                    | Win32Native.WS_EX_TOOLWINDOW
                    | Win32Native.WS_EX_NOACTIVATE;

        _hwnd = Win32Native.CreateWindowExW(
            exStyle,
            WindowClassName,
            "DeskMate Pet",
            Win32Native.WS_POPUP,
            0,
            0,
            1,
            1,
            nint.Zero,
            nint.Zero,
            Win32Native.GetModuleHandleW(null),
            nint.Zero);

        if (_hwnd == nint.Zero)
        {
            throw new InvalidOperationException($"CreateWindowExW failed: {Marshal.GetLastWin32Error()}");
        }

        InstancesByHwnd[_hwnd] = this;
        Win32Native.ShowWindow(_hwnd, Win32Native.SW_SHOWNOACTIVATE);
    }

    /// <summary>Current effective DPI scale factor reported by Windows for this window.</summary>
    public double CurrentDpiScale
    {
        get
        {
            if (_hwnd == nint.Zero)
            {
                return 1.0;
            }

            uint dpi = Win32Native.GetDpiForWindow(_hwnd);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
    }

    /// <summary>Enables or disables full mouse click-through via WS_EX_TRANSPARENT.</summary>
    public void SetClickThrough(bool enabled)
    {
        if (_hwnd == nint.Zero || _clickThrough == enabled)
        {
            return;
        }

        _clickThrough = enabled;
        nint exStyle = Win32Native.GetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE);
        if (enabled)
        {
            exStyle |= Win32Native.WS_EX_TRANSPARENT;
        }
        else
        {
            exStyle &= ~((nint)Win32Native.WS_EX_TRANSPARENT);
        }

        Win32Native.SetWindowLongPtr(_hwnd, Win32Native.GWL_EXSTYLE, exStyle);
        Win32Native.SetWindowPos(
            _hwnd,
            Win32Native.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE | Win32Native.SWP_FRAMECHANGED);
    }

    /// <summary>Shows or hides the pet overlay without stealing focus.</summary>
    public void SetVisible(bool visible)
    {
        if (_hwnd == nint.Zero || _isVisible == visible)
        {
            return;
        }

        _isVisible = visible;
        Win32Native.ShowWindow(_hwnd, visible ? Win32Native.SW_SHOWNOACTIVATE : Win32Native.SW_HIDE);
    }

    /// <summary>Re-asserts HWND_TOPMOST status without activating.</summary>
    public void EnsureTopmost()
    {
        if (_hwnd == nint.Zero || !_isVisible)
        {
            return;
        }

        Win32Native.SetWindowPos(
            _hwnd,
            Win32Native.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Moves the layered window to a new screen position without re-uploading pixel bits.
    /// </summary>
    public void MovePosition(int screenLeft, int screenTop)
    {
        if (_hwnd == nint.Zero || !_isVisible || (_windowLeft == screenLeft && _windowTop == screenTop))
        {
            return;
        }

        _windowLeft = screenLeft;
        _windowTop = screenTop;
        Win32Native.SetWindowPos(
            _hwnd,
            Win32Native.HWND_TOPMOST,
            screenLeft,
            screenTop,
            0,
            0,
            Win32Native.SWP_NOSIZE | Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Updates window position and alpha frame atomically via UpdateLayeredWindow.
    /// </summary>
    public void PresentFrame(
        byte[] pbgraFrame,
        int width,
        int height,
        int screenLeft,
        int screenTop,
        bool flipHorizontal,
        double opacity,
        double rotationRadians = 0.0,
        bool smoothSampling = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hwnd == nint.Zero || !_isVisible)
        {
            return;
        }

        _surface.EnsureSize(width, height);
        _surface.BlitFrame(pbgraFrame, flipHorizontal, rotationRadians, smoothSampling);

        _windowLeft = screenLeft;
        _windowTop = screenTop;

        Win32Native.POINT ptDst = new() { X = screenLeft, Y = screenTop };
        Win32Native.SIZE sz = new() { Width = width, Height = height };
        Win32Native.POINT ptSrc = new() { X = 0, Y = 0 };
        Win32Native.BLENDFUNCTION blend = new()
        {
            BlendOp = Win32Native.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = (byte)Math.Clamp((int)Math.Round(opacity * 255.0), 1, 255),
            AlphaFormat = Win32Native.AC_SRC_ALPHA
        };

        Win32Native.UpdateLayeredWindow(
            _hwnd,
            _surface.ScreenDc,
            ref ptDst,
            ref sz,
            _surface.MemoryDc,
            ref ptSrc,
            0,
            ref blend,
            Win32Native.ULW_ALPHA);
    }

    /// <summary>
    /// Updates window position and tight-trimmed alpha frame with optional spring squash/stretch atomically via UpdateLayeredWindow.
    /// </summary>
    public void PresentTrimmedFrame(
        in TrimmedSpriteFrame frame,
        int screenLeft,
        int screenTop,
        bool flipHorizontal,
        double opacity,
        double rotationRadians = 0.0,
        bool smoothSampling = true,
        double scaleX = 1.0,
        double scaleY = 1.0,
        double anchorX = 0.5,
        double anchorY = 0.92)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hwnd == nint.Zero || !_isVisible)
        {
            return;
        }

        _surface.EnsureSize(frame.CanvasWidth, frame.CanvasHeight);
        _surface.BlitTrimmedFrame(in frame, flipHorizontal, rotationRadians, smoothSampling, scaleX, scaleY, anchorX, anchorY);

        _windowLeft = screenLeft;
        _windowTop = screenTop;

        Win32Native.POINT ptDst = new() { X = screenLeft, Y = screenTop };
        Win32Native.SIZE sz = new() { Width = frame.CanvasWidth, Height = frame.CanvasHeight };
        Win32Native.POINT ptSrc = new() { X = 0, Y = 0 };
        Win32Native.BLENDFUNCTION blend = new()
        {
            BlendOp = Win32Native.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = (byte)Math.Clamp((int)Math.Round(opacity * 255.0), 1, 255),
            AlphaFormat = Win32Native.AC_SRC_ALPHA
        };

        Win32Native.UpdateLayeredWindow(
            _hwnd,
            _surface.ScreenDc,
            ref ptDst,
            ref sz,
            _surface.MemoryDc,
            ref ptSrc,
            0,
            ref blend,
            Win32Native.ULW_ALPHA);
    }

    private nint HandleMessage(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32Native.WM_NCHITTEST:
            {
                if (_clickThrough)
                {
                    return Win32Native.HTTRANSPARENT;
                }

                int screenX = SignedLowWord(lParam);
                int screenY = SignedHighWord(lParam);
                return IsOpaqueAtScreenPoint(screenX, screenY)
                    ? Win32Native.HTCLIENT
                    : Win32Native.HTTRANSPARENT;
            }

            case Win32Native.WM_LBUTTONDOWN:
            {
                if (Win32Native.GetCursorPos(out Win32Native.POINT pt))
                {
                    _isMouseDown = true;
                    _isDragging = false;
                    _mouseDownX = pt.X;
                    _mouseDownY = pt.Y;
                    Win32Native.SetCapture(hWnd);
                }
                return nint.Zero;
            }

            case Win32Native.WM_LBUTTONDBLCLK:
            {
                _isMouseDown = false;
                _isDragging = false;
                Win32Native.ReleaseCapture();
                DoubleClicked?.Invoke();
                return nint.Zero;
            }

            case Win32Native.WM_MOUSEMOVE:
            {
                if (Win32Native.GetCursorPos(out Win32Native.POINT pt))
                {
                    if (_isMouseDown)
                    {
                        if (!_isDragging)
                        {
                            int dx = pt.X - _mouseDownX;
                            int dy = pt.Y - _mouseDownY;
                            if ((dx * dx) + (dy * dy) >= DragThresholdPhysicalPx * DragThresholdPhysicalPx)
                            {
                                _isDragging = true;
                                DragStarted?.Invoke(_mouseDownX, _mouseDownY);
                            }
                        }

                        if (_isDragging)
                        {
                            DragMoved?.Invoke(pt.X, pt.Y);
                        }
                    }
                    else
                    {
                        HoverMoved?.Invoke(pt.X, pt.Y);
                    }
                }
                return nint.Zero;
            }

            case Win32Native.WM_LBUTTONUP:
            {
                if (_isMouseDown)
                {
                    _isMouseDown = false;
                    Win32Native.ReleaseCapture();
                    if (_isDragging)
                    {
                        _isDragging = false;
                        DragEnded?.Invoke();
                    }
                    else
                    {
                        Clicked?.Invoke();
                    }
                }
                return nint.Zero;
            }

            case Win32Native.WM_RBUTTONUP:
            {
                if (Win32Native.GetCursorPos(out Win32Native.POINT pt))
                {
                    RightClicked?.Invoke(pt.X, pt.Y);
                }
                return nint.Zero;
            }

            case Win32Native.WM_DPICHANGED:
            {
                int newDpi = (int)(wParam.ToInt64() & 0xFFFF);
                if (newDpi > 0)
                {
                    DpiChanged?.Invoke(newDpi / 96.0);
                }
                return nint.Zero;
            }

            case Win32Native.WM_DISPLAYCHANGE:
            case Win32Native.WM_SETTINGCHANGE:
            {
                DisplayEnvironmentChanged?.Invoke();
                return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
            }

            case Win32Native.WM_DESTROY:
            {
                InstancesByHwnd.Remove(hWnd);
                return nint.Zero;
            }

            default:
                return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
        }
    }

    private bool IsOpaqueAtScreenPoint(int screenX, int screenY)
    {
        byte* ptr = (byte*)_surface.BitsPointer;
        int w = _surface.Width;
        int h = _surface.Height;
        if (ptr is null || w <= 0 || h <= 0)
        {
            return false;
        }

        int localX = screenX - _windowLeft;
        int localY = screenY - _windowTop;
        if (localX < 0 || localX >= w || localY < 0 || localY >= h)
        {
            return false;
        }

        int alphaIndex = ((localY * w) + localX) * 4 + 3;
        return ptr[alphaIndex] >= AlphaHitThreshold;
    }

    private static void EnsureClassRegistered()
    {
        if (_classRegistered)
        {
            return;
        }

        _staticWndProcRef = StaticWndProc;
        nint procPtr = Marshal.GetFunctionPointerForDelegate(_staticWndProcRef);

        fixed (char* clsPtr = WindowClassName)
        {
            Win32Native.WNDCLASSEXW wndClass = new()
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEXW>(),
                style = Win32Native.CS_DBLCLKS,
                lpfnWndProc = procPtr,
                hInstance = Win32Native.GetModuleHandleW(null),
                hCursor = Win32Native.LoadCursorW(nint.Zero, Win32Native.IDC_ARROW),
                lpszClassName = clsPtr
            };

            ushort atom = Win32Native.RegisterClassExW(ref wndClass);
            if (atom == 0)
            {
                throw new InvalidOperationException($"RegisterClassExW failed: {Marshal.GetLastWin32Error()}");
            }
        }

        _classRegistered = true;
    }

    private static nint StaticWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (InstancesByHwnd.TryGetValue(hWnd, out LayeredSpriteWindow? instance))
        {
            return instance.HandleMessage(hWnd, msg, wParam, lParam);
        }

        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static int SignedLowWord(nint value) => (short)(value.ToInt64() & 0xFFFF);

    private static int SignedHighWord(nint value) => (short)((value.ToInt64() >> 16) & 0xFFFF);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hwnd != nint.Zero)
        {
            InstancesByHwnd.Remove(_hwnd);
            Win32Native.DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }

        _surface.Dispose();
    }
}
