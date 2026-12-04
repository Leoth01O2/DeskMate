using System.IO;
using DeskMate.App.Host;
using DeskMate.Platform.Windows.Services;
using Forms = System.Windows.Forms;

namespace DeskMate.App.UI;

/// <summary>
/// Manages the Windows system tray icon and shared iOS-style Liquid Glass floating Control Center menu
/// triggered identically on tray right-click and desktop pet right-click.
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private readonly PetRuntimeHost _host;
    private readonly Action _openSettingsAction;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly LiquidGlassContextMenu _glassMenu;
    private Icon? _ownedIcon;
    private Views.QuickReminderDialog? _quickReminderDialog;
    private bool _disposed;

    public TrayIconController(PetRuntimeHost host, Action openSettingsAction, Action exitAction)
    {
        _host = host;
        _openSettingsAction = openSettingsAction;

        _glassMenu = new LiquidGlassContextMenu(
            host,
            openSettingsAction,
            OpenQuickReminderDialog,
            exitAction);

        _ownedIcon = LoadTrayIcon();
        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "DeskMate",
            Icon = _ownedIcon,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => _openSettingsAction();
        _notifyIcon.MouseUp += OnNotifyIconMouseUp;
    }

    /// <summary>Shows the Liquid Glass menu cleanly at the specified physical screen point.</summary>
    public void ShowAtScreenPoint(int physicalX, int physicalY)
    {
        if (_disposed)
        {
            return;
        }

        _glassMenu.ShowAtScreenPoint(physicalX, physicalY);
    }

    /// <summary>Refreshes theme brushes and backdrop dynamically when OS Light/Dark preference switches.</summary>
    public void RefreshTheme()
    {
        if (!_disposed)
        {
            _glassMenu.RefreshTheme();
        }
    }

    private void OnNotifyIconMouseUp(object? sender, Forms.MouseEventArgs e)
    {
        if (_disposed || e.Button != Forms.MouseButtons.Right)
        {
            return;
        }

        if (WindowsScreenService.TryGetCursorPosition(out int cx, out int cy))
        {
            ShowAtScreenPoint(cx, cy);
        }
        else
        {
            System.Drawing.Point fallback = Forms.Control.MousePosition;
            ShowAtScreenPoint(fallback.X, fallback.Y);
        }
    }

    private void OpenQuickReminderDialog()
    {
        if (_disposed)
        {
            return;
        }

        if (_quickReminderDialog is not null && _quickReminderDialog.IsVisible)
        {
            _quickReminderDialog.Activate();
            return;
        }

        Views.QuickReminderDialog dlg = new(_host.Settings.Language);
        _quickReminderDialog = dlg;
        try
        {
            if (dlg.ShowDialog() == true)
            {
                _host.StartQuickReminder(dlg.SelectedMinutes, dlg.ReminderNote);
            }
        }
        finally
        {
            if (ReferenceEquals(_quickReminderDialog, dlg))
            {
                _quickReminderDialog = null;
            }
        }
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource?.Stream is not null)
            {
                using Stream stream = resource.Stream;
                return new Icon(stream);
            }
        }
        catch
        {
            // Fall through to executable icon.
        }

        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
            {
                Icon? extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted is not null)
                {
                    return extracted;
                }
            }
        }
        catch
        {
            // Fall back to system icon below.
        }

        return (Icon)SystemIcons.Application.Clone();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _quickReminderDialog?.Close();
        _quickReminderDialog = null;
        _notifyIcon.Visible = false;
        _notifyIcon.MouseUp -= OnNotifyIconMouseUp;
        _notifyIcon.Dispose();
        _glassMenu.Dispose();
        _ownedIcon?.Dispose();
        _ownedIcon = null;
    }
}
