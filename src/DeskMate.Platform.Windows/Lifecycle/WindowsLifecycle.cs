using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using DeskMate.Platform.Windows.Native;
using Microsoft.Win32;

namespace DeskMate.Platform.Windows.Lifecycle;

/// <summary>
/// Centralizes static SystemEvents subscriptions and guarantees full unsubscription on Dispose to avoid leaks.
/// </summary>
public sealed class WindowsEnvironmentMonitor : IDisposable
{
    private DateTimeOffset? _suspendedAtUtc;
    private bool _disposed;

    /// <summary>Fired when display resolution, DPI, or work area changes.</summary>
    public event Action? DisplayOrThemeChanged;

    /// <summary>Fired when the system wakes from sleep/hibernate, carrying approximate sleep duration.</summary>
    public event Action<TimeSpan>? SystemResumed;

    /// <summary>Initializes event subscriptions.</summary>
    public WindowsEnvironmentMonitor()
    {
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => DisplayOrThemeChanged?.Invoke();

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
        {
            DisplayOrThemeChanged?.Invoke();
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _suspendedAtUtc = DateTimeOffset.UtcNow;
        }
        else if (e.Mode == PowerModes.Resume)
        {
            TimeSpan elapsed = _suspendedAtUtc.HasValue
                ? DateTimeOffset.UtcNow - _suspendedAtUtc.Value
                : TimeSpan.Zero;
            _suspendedAtUtc = null;
            SystemResumed?.Invoke(elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }
}

/// <summary>
/// Enforces single-instance execution per user session and forwards activation commands over a Named Pipe.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenTask;
    private bool _disposed;

    /// <summary>True when this process owns the primary instance lock.</summary>
    public bool IsPrimaryInstance { get; }

    /// <summary>Fired on the primary instance when a second launch sends a command.</summary>
    public event Action<string>? CommandReceived;

    /// <summary>Attempts to acquire the per-user mutex.</summary>
    public SingleInstanceGuard(string appId = "DeskMate_App")
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        string safeId = $"{appId}_{sid.Replace('\\', '_')}";
        _pipeName = $"Pipe_{safeId}";
        _mutex = new Mutex(initiallyOwned: true, name: $"Local\\{safeId}", createdNew: out bool createdNew);
        IsPrimaryInstance = createdNew;
    }

    /// <summary>Starts listening for commands from secondary launches.</summary>
    public void StartListening()
    {
        if (!IsPrimaryInstance || _listenTask is not null)
        {
            return;
        }

        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    /// <summary>Notifies the running primary instance and exits gracefully.</summary>
    public bool TryNotifyPrimary(string command = "open-settings")
    {
        try
        {
            using NamedPipeClientStream client = new(".", _pipeName, PipeDirection.Out);
            client.Connect(800);
            using StreamWriter writer = new(client);
            writer.WriteLine(command);
            writer.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using NamedPipeServerStream server = new(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using StreamReader reader = new(server);
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    CommandReceived?.Invoke(line.Trim());
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if released on another thread during shutdown.
            }
        }

        _mutex.Dispose();
    }
}

/// <summary>
/// Manages per-user Windows sign-in startup registration without requiring elevation.
/// </summary>
public static class WindowsStartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DeskMate";

    /// <summary>Checks whether DeskMate is registered in HKCU Run.</summary>
    public static bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Enables or disables automatic startup for the current user.</summary>
    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return false;
            }

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return false;
                }

                key.SetValue(ValueName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Reads OS Dark/Light preference and applies DWM immersive dark title bar before window show to avoid white flash.
/// </summary>
public static class DwmThemeHelper
{
    /// <summary>Returns true when Windows AppsUseLightTheme is 0 (Dark Mode).</summary>
    public static bool IsWindowsDarkMode()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            object? value = key?.GetValue("AppsUseLightTheme");
            return value is int intVal && intVal == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Applies Windows 11 dark/light frame title bar attribute to an HWND.</summary>
    public static void ApplyTitleBarTheme(nint hwnd, bool dark)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        int useDark = dark ? 1 : 0;
        _ = Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
    }

    /// <summary>
    /// Enables Windows 11 native Acrylic/Mica blur behind custom-chrome or floating Liquid Glass surfaces.
    /// Returns true on Windows 11 builds supporting <c>DWMWA_SYSTEMBACKDROP_TYPE</c>; false on older builds.
    /// </summary>
    public static bool TryEnableLiquidGlassBackdrop(nint hwnd, bool dark, bool useAcrylic = true, bool suppressSystemBorder = false)
    {
        if (hwnd == nint.Zero)
        {
            return false;
        }

        ApplyTitleBarTheme(hwnd, dark);

        int cornerPref = Win32Native.DWMWCP_ROUND;
        _ = Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        if (suppressSystemBorder)
        {
            int noBorder = Win32Native.DWMWA_COLOR_NONE;
            _ = Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
        }

        Win32Native.MARGINS margins = new() { LeftWidth = -1, RightWidth = -1, TopHeight = -1, BottomHeight = -1 };
        _ = Win32Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);

        int backdrop = useAcrylic ? Win32Native.DWMSBT_TRANSIENTWINDOW : Win32Native.DWMSBT_MAINWINDOW;
        return Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) == 0;
    }

    /// <summary>Moves input focus cleanly to a newly opened floating menu or window.</summary>
    public static void BringToForeground(nint hwnd)
    {
        if (hwnd != nint.Zero)
        {
            _ = Win32Native.SetForegroundWindow(hwnd);
        }
    }

    /// <summary>Enables Per-Monitor V2 DPI awareness for the process before creating windows.</summary>
    public static void EnablePerMonitorDpiV2()
    {
        _ = Win32Native.SetProcessDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    }

    /// <summary>Gets the current process GDI object handle count and working set MB for diagnostics.</summary>
    public static (double WorkingSetMb, uint GdiHandles) GetDiagnosticsSnapshot()
    {
        using Process p = Process.GetCurrentProcess();
        p.Refresh();
        double ramMb = p.WorkingSet64 / (1024.0 * 1024.0);
        uint gdi = Win32Native.CurrentGdiObjectCount();
        return (ramMb, gdi);
    }
}

/// <summary>
/// Requests 1ms OS timer granularity only while active animations/drags run, restoring power-saving defaults when idle.
/// </summary>
public sealed class HighPrecisionTimerController : IDisposable
{
    private bool _active;
    private bool _disposed;

    /// <summary>Enables or disables 1ms timer resolution cleanly.</summary>
    public void SetActive(bool active)
    {
        if (_disposed || _active == active)
        {
            return;
        }

        if (active)
        {
            if (Win32Native.timeBeginPeriod(1) == 0)
            {
                _active = true;
            }
        }
        else
        {
            _ = Win32Native.timeEndPeriod(1);
            _active = false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        SetActive(false);
        _disposed = true;
    }
}
