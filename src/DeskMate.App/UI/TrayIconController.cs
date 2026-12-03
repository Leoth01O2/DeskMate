using System.IO;
using DeskMate.App.Host;
using DeskMate.App.Localization;
using DeskMate.Core.Models;
using DeskMate.Platform.Windows.Lifecycle;
using Forms = System.Windows.Forms;

namespace DeskMate.App.UI;

/// <summary>
/// Manages the Windows system tray icon and shared dark/light adaptive context menu.
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private readonly PetRuntimeHost _host;
    private readonly Action _openSettingsAction;
    private readonly Action _exitAction;
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private Icon? _ownedIcon;
    private bool _disposed;

    public TrayIconController(PetRuntimeHost host, Action openSettingsAction, Action exitAction)
    {
        _host = host;
        _openSettingsAction = openSettingsAction;
        _exitAction = exitAction;

        _menu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = true,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular)
        };
        ApplyThemeRenderer();

        _ownedIcon = LoadTrayIcon();
        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "DeskMate",
            Icon = _ownedIcon,
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => _openSettingsAction();
        _menu.Opening += (_, _) => RebuildMenu();
    }

    /// <summary>Shows the context menu cleanly at the specified physical screen point (e.g. pet right-click).</summary>
    public void ShowAtScreenPoint(int physicalX, int physicalY)
    {
        if (_disposed)
        {
            return;
        }

        ApplyThemeRenderer();
        RebuildMenu();
        _menu.Show(physicalX, physicalY);
    }

    public void RefreshTheme()
    {
        if (!_disposed)
        {
            ApplyThemeRenderer();
        }
    }

    private void ApplyThemeRenderer()
    {
        bool dark = DwmThemeHelper.IsWindowsDarkMode();
        _menu.Renderer = new FluentToolStripRenderer(dark);
    }

    private void RebuildMenu()
    {
        _menu.Items.Clear();

        AppSettings settings = _host.Settings;
        AppLanguage lang = settings.Language;

        Forms.ToolStripMenuItem openSettings = new(Localizer.Get(lang, "TraySettings"))
        {
            Font = new Font(_menu.Font, FontStyle.Bold)
        };
        openSettings.Click += (_, _) => _openSettingsAction();
        _menu.Items.Add(openSettings);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        Forms.ToolStripMenuItem charMenu = new(Localizer.Get(lang, "TrayCharacter"));
        foreach (CharacterPackDescriptor pack in _host.Characters)
        {
            Forms.ToolStripMenuItem item = new(pack.Manifest.Name)
            {
                Checked = string.Equals(pack.Manifest.Id, settings.ActiveCharacterId, StringComparison.OrdinalIgnoreCase)
            };
            string id = pack.Manifest.Id;
            item.Click += (_, _) => _host.SelectCharacter(id);
            charMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(charMenu);

        Forms.ToolStripMenuItem modeFree = new(Localizer.Get(lang, "TrayModeFree"))
        {
            Checked = settings.MovementMode == MovementMode.FreeRoam
        };
        modeFree.Click += (_, _) => _host.SetMovementMode(MovementMode.FreeRoam);

        Forms.ToolStripMenuItem modePinned = new(Localizer.Get(lang, "TrayModePinned"))
        {
            Checked = settings.MovementMode == MovementMode.Pinned
        };
        modePinned.Click += (_, _) => _host.SetMovementMode(MovementMode.Pinned);

        _menu.Items.Add(modeFree);
        _menu.Items.Add(modePinned);

        Forms.ToolStripMenuItem clickThrough = new(Localizer.Get(lang, "TrayClickThrough"))
        {
            Checked = settings.ClickThrough
        };
        clickThrough.Click += (_, _) => _host.SetClickThrough(!_host.Settings.ClickThrough);
        _menu.Items.Add(clickThrough);

        Forms.ToolStripMenuItem cursorPlay = new(Localizer.Get(lang, "TrayCursorPlay"))
        {
            Checked = settings.EnableCursorPlay
        };
        cursorPlay.Click += (_, _) => _host.SetCursorPlayEnabled(!_host.Settings.EnableCursorPlay);
        _menu.Items.Add(cursorPlay);

        Forms.ToolStripMenuItem breakToggle = new($"{Localizer.Get(lang, "TrayBreakEnabled")} ({settings.BreakIntervalMinutes}m)")
        {
            Checked = settings.BreakReminderEnabled
        };
        breakToggle.Click += (_, _) => _host.SetBreakReminderEnabled(!_host.Settings.BreakReminderEnabled);
        _menu.Items.Add(breakToggle);

        Forms.ToolStripMenuItem testBreak = new(Localizer.Get(lang, "TrayTestBreak"));
        testBreak.Click += (_, _) => _host.TriggerBreakReminderNow();
        _menu.Items.Add(testBreak);

        Forms.ToolStripMenuItem summon = new(Localizer.Get(lang, "TraySummon"));
        summon.Click += (_, _) => _host.SummonToCenter();
        _menu.Items.Add(summon);

        _menu.Items.Add(new Forms.ToolStripSeparator());

        Forms.ToolStripMenuItem exit = new(Localizer.Get(lang, "TrayExit"));
        exit.Click += (_, _) => _exitAction();
        _menu.Items.Add(exit);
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
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _ownedIcon?.Dispose();
        _ownedIcon = null;
    }
}
