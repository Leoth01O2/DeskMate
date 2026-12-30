using System.Runtime.InteropServices;
using DeskMate.Platform.Windows.Native;

namespace DeskMate.Platform.Windows.Services;

/// <summary>
/// Hookless typing activity detector combining <c>GetLastInputInfo</c> with mouse-only Raw Input.
/// Never registers a keyboard hook and never reads keystrokes; detects elevated foreground windows
/// so clicks inside administrator apps are not mistaken for typing.
/// </summary>
public sealed unsafe class TypingActivityMonitor : IDisposable
{
    private const double HoldDurationSeconds = 1.8;
    private static readonly string WindowClassName = "DeskMateTypingInputSink";
    private static bool _classRegistered;
    private static WndProcDelegate? _staticWndProcRef;
    private static readonly Dictionary<nint, TypingActivityMonitor> InstancesByHwnd = [];

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly bool _selfElevated;
    private nint _hwnd;
    private bool _rawInputRegistered;
    private int _mouseEventsSincePoll;
    private uint _lastInputTick;
    private bool _hasBaselineTick;
    private double _typingHoldRemainingSec;
    private uint _lastElevatedCheckPid;
    private bool _lastElevatedResult;
    private bool _disposed;

    /// <summary>True when the user appears to have typed recently.</summary>
    public bool IsUserTyping => _typingHoldRemainingSec > 0.0;

    /// <summary>Creates a message-only window subscribed solely to mouse Raw Input notifications.</summary>
    public TypingActivityMonitor()
    {
        _selfElevated = IsProcessElevated(Win32Native.GetCurrentProcess());

        try
        {
            EnsureClassRegistered();
            _hwnd = Win32Native.CreateWindowExW(
                0,
                WindowClassName,
                string.Empty,
                0,
                0,
                0,
                0,
                0,
                Win32Native.HWND_MESSAGE,
                nint.Zero,
                Win32Native.GetModuleHandleW(null),
                nint.Zero);

            if (_hwnd != nint.Zero)
            {
                InstancesByHwnd[_hwnd] = this;
                Win32Native.RAWINPUTDEVICE dev = new()
                {
                    usUsagePage = 0x01, // Generic Desktop Controls
                    usUsage = 0x02,     // Mouse ONLY (never keyboard)
                    dwFlags = Win32Native.RIDEV_INPUTSINK,
                    hwndTarget = _hwnd
                };

                _rawInputRegistered = Win32Native.RegisterRawInputDevices(
                    &dev,
                    1,
                    (uint)Marshal.SizeOf<Win32Native.RAWINPUTDEVICE>());
            }
        }
        catch
        {
            // Non-fatal: gracefully stay passive if OS blocks raw input sink creation.
            _rawInputRegistered = false;
        }
    }

    /// <summary>
    /// Samples global input timestamps and mouse event counters to update <see cref="IsUserTyping"/>.
    /// </summary>
    /// <param name="dtSeconds">Elapsed simulation time in seconds.</param>
    /// <param name="suppressDetection">Set true during synthetic cursor writes so self-input is ignored.</param>
    public void Sample(double dtSeconds, bool suppressDetection = false)
    {
        if (_disposed)
        {
            return;
        }

        double dt = double.IsFinite(dtSeconds) ? Math.Clamp(dtSeconds, 0.0, 0.10) : 0.0;
        if (_typingHoldRemainingSec > 0.0)
        {
            _typingHoldRemainingSec = Math.Max(0.0, _typingHoldRemainingSec - dt);
        }

        int mouseEvents = Interlocked.Exchange(ref _mouseEventsSincePoll, 0);
        if (!_rawInputRegistered)
        {
            return;
        }

        Win32Native.LASTINPUTINFO lii = new() { cbSize = (uint)Marshal.SizeOf<Win32Native.LASTINPUTINFO>() };
        if (!Win32Native.GetLastInputInfo(ref lii))
        {
            return;
        }

        if (!_hasBaselineTick)
        {
            _lastInputTick = lii.dwTime;
            _hasBaselineTick = true;
            return;
        }

        if (lii.dwTime == _lastInputTick)
        {
            return;
        }

        _lastInputTick = lii.dwTime;

        if (suppressDetection || mouseEvents > 0 || IsForegroundWindowElevated())
        {
            if (mouseEvents > 0)
            {
                _typingHoldRemainingSec = Math.Min(_typingHoldRemainingSec, 0.25);
            }
            return;
        }

        _typingHoldRemainingSec = HoldDurationSeconds;
    }

    private nint HandleMessage(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32Native.WM_INPUT)
        {
            uint headerSize = (uint)(8 + (2 * nint.Size));
            uint bufSize = 64;
            byte* buffer = stackalloc byte[64];
            if (Win32Native.GetRawInputData(lParam, Win32Native.RID_INPUT, buffer, ref bufSize, headerSize) >= headerSize)
            {
                uint dwType = *(uint*)buffer;
                if (dwType == Win32Native.RIM_TYPEMOUSE)
                {
                    Interlocked.Increment(ref _mouseEventsSincePoll);
                }
            }
            return nint.Zero;
        }

        if (msg == Win32Native.WM_DESTROY)
        {
            InstancesByHwnd.Remove(hWnd);
            return nint.Zero;
        }

        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private bool IsForegroundWindowElevated()
    {
        if (_selfElevated)
        {
            return false;
        }

        nint fg = Win32Native.GetForegroundWindow();
        if (fg == nint.Zero)
        {
            return false;
        }

        _ = Win32Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0)
        {
            return false;
        }

        if (pid == _lastElevatedCheckPid)
        {
            return _lastElevatedResult;
        }

        _lastElevatedCheckPid = pid;
        nint proc = Win32Native.OpenProcess(Win32Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (proc == nint.Zero)
        {
            _lastElevatedResult = true; // Access denied means higher integrity level.
            return true;
        }

        try
        {
            _lastElevatedResult = IsProcessElevated(proc);
            return _lastElevatedResult;
        }
        finally
        {
            Win32Native.CloseHandle(proc);
        }
    }

    private static bool IsProcessElevated(nint processHandle)
    {
        if (!Win32Native.OpenProcessToken(processHandle, Win32Native.TOKEN_QUERY, out nint token))
        {
            return true;
        }

        try
        {
            return Win32Native.GetTokenInformation(
                token,
                Win32Native.TokenElevation,
                out int elevated,
                sizeof(int),
                out _) && elevated != 0;
        }
        finally
        {
            Win32Native.CloseHandle(token);
        }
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
            Win32Native.WNDCLASSEXW wc = new()
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEXW>(),
                lpfnWndProc = procPtr,
                hInstance = Win32Native.GetModuleHandleW(null),
                lpszClassName = clsPtr
            };

            ushort atom = Win32Native.RegisterClassExW(ref wc);
            if (atom == 0)
            {
                throw new InvalidOperationException($"RegisterClassExW failed for typing sink: {Marshal.GetLastWin32Error()}");
            }
        }

        _classRegistered = true;
    }

    private static nint StaticWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (InstancesByHwnd.TryGetValue(hWnd, out TypingActivityMonitor? instance))
        {
            return instance.HandleMessage(hWnd, msg, wParam, lParam);
        }

        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_rawInputRegistered)
        {
            Win32Native.RAWINPUTDEVICE removeDev = new()
            {
                usUsagePage = 0x01,
                usUsage = 0x02,
                dwFlags = Win32Native.RIDEV_REMOVE,
                hwndTarget = nint.Zero
            };
            _ = Win32Native.RegisterRawInputDevices(&removeDev, 1, (uint)Marshal.SizeOf<Win32Native.RAWINPUTDEVICE>());
            _rawInputRegistered = false;
        }

        if (_hwnd != nint.Zero)
        {
            InstancesByHwnd.Remove(_hwnd);
            Win32Native.DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }
    }
}
