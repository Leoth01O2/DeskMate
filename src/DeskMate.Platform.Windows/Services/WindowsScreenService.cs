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
}
