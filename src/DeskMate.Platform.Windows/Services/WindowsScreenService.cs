using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskMate.Core.Models;
using DeskMate.Core.Services;
using DeskMate.Platform.Windows.Native;

namespace DeskMate.Platform.Windows.Services;

/// <summary>
/// Queries Windows multi-monitor physical bounds, work areas, effective DPI, and per-monitor fullscreen occlusion.
/// </summary>
public sealed unsafe class WindowsScreenService : IScreenService
{
    private static readonly nint WaitCursorHandle = Win32Native.LoadCursorW(nint.Zero, Win32Native.IDC_WAIT);
    private static readonly nint AppStartingCursorHandle = Win32Native.LoadCursorW(nint.Zero, Win32Native.IDC_APPSTARTING);

    private static readonly HashSet<string> IgnoredShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "WorkerW",
        "Progman",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow"
    };

    private static readonly HashSet<string> IgnoredShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer",
        "StartMenuExperienceHost",
        "SearchHost",
        "SearchApp",
        "ShellExperienceHost",
        "LockApp"
    };

    /// <inheritdoc />
    public IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        List<MonitorDescriptor> monitors = [];
        GCHandle handle = GCHandle.Alloc(monitors);
        try
        {
            Win32Native.EnumDisplayMonitors(nint.Zero, nint.Zero, &EnumMonitorCallback, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        if (monitors.Count == 0)
        {
            monitors.Add(new MonitorDescriptor(
                "PRIMARY",
                new ScreenRect(0, 0, 1920, 1080),
                new ScreenRect(0, 0, 1920, 1032),
                1.0,
                true));
        }

        return monitors;
    }

    /// <inheritdoc />
    public MonitorDescriptor GetMonitorAt(int physicalX, int physicalY)
    {
        Win32Native.POINT pt = new() { X = physicalX, Y = physicalY };
        nint hMon = Win32Native.MonitorFromPoint(pt, Win32Native.MONITOR_DEFAULTTONEAREST);
        if (hMon != nint.Zero && TryReadMonitor(hMon, out MonitorDescriptor? descriptor))
        {
            return descriptor!;
        }

        IReadOnlyList<MonitorDescriptor> all = GetMonitors();
        return all.FirstOrDefault(m => m.IsPrimary) ?? all[0];
    }

    /// <inheritdoc />
    public bool IsMonitorCoveredByFullscreenApp(MonitorDescriptor monitor)
    {
        nint fg = Win32Native.GetForegroundWindow();
        if (fg == nint.Zero || fg == Win32Native.GetShellWindow())
        {
            return false;
        }

        char* classBuf = stackalloc char[256];
        int len = Win32Native.GetClassName(fg, classBuf, 256);
        string className = len > 0 ? new string(classBuf, 0, len) : string.Empty;

        // Avoid WorkerW / Progman / Shell_TrayWnd desktop false positives on Windows 10/11.
        if (IgnoredShellClasses.Contains(className))
        {
            return false;
        }

        // Ignore normal maximized windows that still have a title bar (minimize / maximize / close X).
        nint style = Win32Native.GetWindowLongPtr(fg, Win32Native.GWL_STYLE);
        if ((style.ToInt64() & Win32Native.WS_CAPTION) == Win32Native.WS_CAPTION)
        {
            return false;
        }

        Win32Native.RECT rect;
        if (Win32Native.DwmGetWindowAttribute(
                fg,
                Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                out rect,
                sizeof(Win32Native.RECT)) != 0)
        {
            if (!Win32Native.GetWindowRect(fg, out rect))
            {
                return false;
            }
        }

        // Verify the true borderless/exclusive fullscreen window covers the specific monitor where the pet lives.
        bool coversTargetMonitor =
            rect.Left <= monitor.Bounds.Left &&
            rect.Top <= monitor.Bounds.Top &&
            rect.Right >= monitor.Bounds.Right &&
            rect.Bottom >= monitor.Bounds.Bottom;

        if (!coversTargetMonitor)
        {
            return false;
        }

        try
        {
            _ = Win32Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId)
            {
                return false;
            }

            using Process proc = Process.GetProcessById((int)pid);
            if (IgnoredShellProcesses.Contains(proc.ProcessName))
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Reads the current physical cursor position cleanly via Win32 GetCursorPos.</summary>
    public static bool TryGetCursorPosition(out int x, out int y)
    {
        if (Win32Native.GetCursorPos(out Win32Native.POINT pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    /// <summary>Moves the physical OS cursor safely via Win32 SetCursorPos.</summary>
    public static bool TrySetCursorPosition(int x, int y) => Win32Native.SetCursorPos(x, y);

    /// <summary>Checks whether any primary mouse button is currently held down by the user.</summary>
    public static bool IsAnyMouseButtonDown() =>
        (Win32Native.GetAsyncKeyState(Win32Native.VK_LBUTTON) & 0x8000) != 0 ||
        (Win32Native.GetAsyncKeyState(Win32Native.VK_RBUTTON) & 0x8000) != 0 ||
        (Win32Native.GetAsyncKeyState(Win32Native.VK_MBUTTON) & 0x8000) != 0;

    /// <inheritdoc />
    public IReadOnlyList<ScreenRect> GetVisibleWindowPlatforms(MonitorDescriptor monitor) =>
        GetVisibleWindowPlatformInfos(monitor).Select(static p => p.Bounds).ToList();

    /// <inheritdoc />
    public IReadOnlyList<WindowPlatformInfo> GetVisibleWindowPlatformInfos(MonitorDescriptor monitor)
    {
        WindowPlatformQuery query = new(monitor, (uint)Environment.ProcessId, Win32Native.GetShellWindow());
        GCHandle handle = GCHandle.Alloc(query);
        try
        {
            Win32Native.EnumWindows(&EnumWindowPlatformsCallback, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return query.Platforms;
    }

    /// <inheritdoc />
    public bool TryGetWindowBounds(nint windowHandle, out ScreenRect bounds)
    {
        bounds = default;
        if (windowHandle == nint.Zero || !Win32Native.IsWindowVisible(windowHandle) || Win32Native.IsIconic(windowHandle))
        {
            return false;
        }

        if (Win32Native.DwmGetWindowAttribute(windowHandle, Win32Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return false;
        }

        Win32Native.RECT rect;
        if (Win32Native.DwmGetWindowAttribute(windowHandle, Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, sizeof(Win32Native.RECT)) != 0)
        {
            if (!Win32Native.GetWindowRect(windowHandle, out rect))
            {
                return false;
            }
        }

        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;
        if (w < 160 || h < 80)
        {
            return false;
        }

        MonitorDescriptor mon = GetMonitorAt((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        ScreenRect work = mon.WorkArea;
        if (rect.Left <= work.Left + 12 && rect.Top <= work.Top + 24 &&
            rect.Right >= work.Right - 12 && rect.Bottom >= work.Bottom - 24)
        {
            return false; // Maximized or full-work-area window cannot stay perched cleanly.
        }

        bounds = new ScreenRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int EnumWindowPlatformsCallback(nint hWnd, nint lParam)
    {
        GCHandle handle = GCHandle.FromIntPtr(lParam);
        if (handle.Target is not WindowPlatformQuery query)
        {
            return 0;
        }

        if (query.Platforms.Count >= 6)
        {
            return 0;
        }

        if (!Win32Native.IsWindowVisible(hWnd) || Win32Native.IsIconic(hWnd) || hWnd == query.ShellHwnd)
        {
            return 1;
        }

        nint exStyle = Win32Native.GetWindowLongPtr(hWnd, Win32Native.GWL_EXSTYLE);
        if ((exStyle.ToInt64() & Win32Native.WS_EX_TOOLWINDOW) != 0)
        {
            return 1;
        }

        _ = Win32Native.GetWindowThreadProcessId(hWnd, out uint pid);
        if (pid == 0 || pid == query.SelfPid)
        {
            return 1;
        }

        if (Win32Native.DwmGetWindowAttribute(hWnd, Win32Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
        {
            return 1;
        }

        char* classBuf = stackalloc char[128];
        int len = Win32Native.GetClassName(hWnd, classBuf, 128);
        string className = len > 0 ? new string(classBuf, 0, len) : string.Empty;
        if (IgnoredShellClasses.Contains(className))
        {
            return 1;
        }

        Win32Native.RECT rect;
        if (Win32Native.DwmGetWindowAttribute(hWnd, Win32Native.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, sizeof(Win32Native.RECT)) != 0)
        {
            if (!Win32Native.GetWindowRect(hWnd, out rect))
            {
                return 1;
            }
        }

        ScreenRect work = query.Monitor.WorkArea;
        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;
        if (w < 160 || h < 80)
        {
            return 1;
        }

        bool intersectsMonitor = rect.Right > work.Left && rect.Left < work.Right && rect.Bottom > work.Top && rect.Top < work.Bottom;
        if (!intersectsMonitor)
        {
            return 1;
        }

        // Stop scanning Z-order underneath a maximized/full-work-area opaque window.
        if (rect.Left <= work.Left + 12 && rect.Top <= work.Top + 24 &&
            rect.Right >= work.Right - 12 && rect.Bottom >= work.Bottom - 24)
        {
            return 0;
        }

        if (rect.Top >= work.Top + 48 && rect.Top < work.Bottom - 40)
        {
            query.Platforms.Add(new WindowPlatformInfo(hWnd, new ScreenRect(rect.Left, rect.Top, rect.Right, rect.Bottom)));
        }

        return 1;
    }

    private sealed class WindowPlatformQuery(MonitorDescriptor monitor, uint selfPid, nint shellHwnd)
    {
        public MonitorDescriptor Monitor { get; } = monitor;
        public uint SelfPid { get; } = selfPid;
        public nint ShellHwnd { get; } = shellHwnd;
        public List<WindowPlatformInfo> Platforms { get; } = [];
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static int EnumMonitorCallback(nint hMonitor, nint hdcMonitor, Win32Native.RECT* lprcMonitor, nint dwData)
    {
        GCHandle handle = GCHandle.FromIntPtr(dwData);
        if (handle.Target is List<MonitorDescriptor> list && TryReadMonitor(hMonitor, out MonitorDescriptor? descriptor) && descriptor is not null)
        {
            list.Add(descriptor);
        }

        return 1;
    }

    private static bool TryReadMonitor(nint hMonitor, out MonitorDescriptor? descriptor)
    {
        Win32Native.MONITORINFOEXW info = new()
        {
            cbSize = (uint)Marshal.SizeOf<Win32Native.MONITORINFOEXW>()
        };

        if (!Win32Native.GetMonitorInfo(hMonitor, ref info))
        {
            descriptor = null;
            return false;
        }

        double dpiScale = 1.0;
        if (Win32Native.GetDpiForMonitor(hMonitor, Win32Native.MDT_EFFECTIVE_DPI, out uint dpiX, out uint _) == 0 && dpiX > 0)
        {
            dpiScale = dpiX / 96.0;
        }

        string device = new(info.szDevice);
        int nullIdx = device.IndexOf('\0');
        if (nullIdx >= 0)
        {
            device = device[..nullIdx];
        }

        descriptor = new MonitorDescriptor(
            device,
            new ScreenRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
            new ScreenRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
            dpiScale,
            (info.dwFlags & 1) != 0);
        return true;
    }

    /// <summary>
    /// Returns true when the global Windows cursor currently shows a busy or starting spinner.
    /// </summary>
    public static bool IsSystemCursorBusy()
    {
        Win32Native.CURSORINFO ci = new() { cbSize = (uint)Marshal.SizeOf<Win32Native.CURSORINFO>() };
        if (!Win32Native.GetCursorInfo(ref ci))
        {
            return false;
        }

        return ci.hCursor != nint.Zero && (ci.hCursor == WaitCursorHandle || ci.hCursor == AppStartingCursorHandle);
    }
}
