using System.IO;
using DeskMate.App.Host;
using DeskMate.App.Localization;
using DeskMate.Core.Engine;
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
    private Views.QuickReminderDialog? _quickReminderDialog;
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

        IReadOnlyList<SquadMemberSnapshot> squad = _host.GetSquadMembers();
        string squadTitle = squad.Count > 1
            ? $"{Localizer.Get(lang, "TraySquadMenu")} ({squad.Count}/{AppSettings.MaxTotalPets})"
            : Localizer.Get(lang, "TraySquadMenu");
        Forms.ToolStripMenuItem squadMenu = new(squadTitle)
        {
            Checked = squad.Count > 1
        };

        Forms.ToolStripMenuItem addCompanionMenu = new(
            squad.Count >= AppSettings.MaxTotalPets
                ? Localizer.Get(lang, "TraySquadMaxReached")
                : Localizer.Get(lang, "TraySquadAdd"))
        {
            Enabled = squad.Count < AppSettings.MaxTotalPets
        };
        foreach (CharacterPackDescriptor pack in _host.Characters)
        {
            Forms.ToolStripMenuItem spawnItem = new(pack.Manifest.Name);
            string spawnId = pack.Manifest.Id;
            spawnItem.Click += (_, _) => _host.AddSquadPet(spawnId);
            addCompanionMenu.DropDownItems.Add(spawnItem);
        }
        squadMenu.DropDownItems.Add(addCompanionMenu);

        if (squad.Count > 1)
        {
            squadMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
            foreach (SquadMemberSnapshot member in squad)
            {
                if (member.IsPrimary)
                {
                    continue;
                }

                string dismissLabel = string.Format(
                    System.Globalization.CultureInfo.CurrentCulture,
                    Localizer.Get(lang, "TraySquadRemoveItem"),
                    member.SlotIndex + 1,
                    member.CharacterName);
                Forms.ToolStripMenuItem removeItem = new(dismissLabel);
                int slot = member.SlotIndex;
                removeItem.Click += (_, _) => _host.RemoveSquadPet(slot);
                squadMenu.DropDownItems.Add(removeItem);
            }

            squadMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
            Forms.ToolStripMenuItem clearExtras = new(Localizer.Get(lang, "TraySquadClearExtras"));
            clearExtras.Click += (_, _) => _host.ClearExtraSquadPets();
            squadMenu.DropDownItems.Add(clearExtras);
        }

        _menu.Items.Add(squadMenu);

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

        Forms.ToolStripMenuItem cursorControl = new(Localizer.Get(lang, "TrayCursorControl"))
        {
            Checked = settings.EnableCursorControl
        };
        cursorControl.Click += (_, _) => _host.SetCursorControlEnabled(!_host.Settings.EnableCursorControl);
        _menu.Items.Add(cursorControl);

        Forms.ToolStripMenuItem audioVibe = new(Localizer.Get(lang, "TrayAudioVibe"))
        {
            Checked = settings.EnableAudioVibe
        };
        audioVibe.Click += (_, _) => _host.SetAudioVibeEnabled(!_host.Settings.EnableAudioVibe);
        _menu.Items.Add(audioVibe);

        FocusTimerSnapshot focusSnap = _host.GetFocusSnapshot();
        string focusTitle = Localizer.Get(lang, "TrayFocusMenu");
        if (focusSnap.IsActive)
        {
            TimeSpan rem = TimeSpan.FromSeconds(focusSnap.RemainingSeconds);
            string paused = focusSnap.IsPaused ? Localizer.Get(lang, "FocusPausedSuffix") : string.Empty;
            focusTitle = $"{focusTitle} ({rem:mm\\:ss}{paused})";
        }

        Forms.ToolStripMenuItem focusMenu = new(focusTitle)
        {
            Checked = focusSnap.IsActive
        };

        if (focusSnap.IsActive)
        {
            string pauseText = Localizer.Get(lang, focusSnap.IsPaused ? "TrayFocusResume" : "TrayFocusPause");
            Forms.ToolStripMenuItem pauseFocus = new(pauseText);
            pauseFocus.Click += (_, _) => _host.ToggleFocusTimerPause();
            focusMenu.DropDownItems.Add(pauseFocus);

            if (focusSnap.Mode == FocusTimerMode.PomodoroFocus)
            {
                Forms.ToolStripMenuItem breakNow = new(Localizer.Get(lang, "TrayFocusBreakNow"));
                breakNow.Click += (_, _) => _host.StartPomodoroBreak(5);
                focusMenu.DropDownItems.Add(breakNow);
            }

            Forms.ToolStripMenuItem stopFocus = new(Localizer.Get(lang, "TrayFocusStop"));
            stopFocus.Click += (_, _) => _host.StopFocusTimer();
            focusMenu.DropDownItems.Add(stopFocus);
            focusMenu.DropDownItems.Add(new Forms.ToolStripSeparator());
        }

        Forms.ToolStripMenuItem startPomodoro = new(Localizer.Get(lang, "TrayPomodoroStart"));
        startPomodoro.Click += (_, _) => _host.StartPomodoro(25, 5);
        focusMenu.DropDownItems.Add(startPomodoro);
        focusMenu.DropDownItems.Add(new Forms.ToolStripSeparator());

        AddQuickPresetMenuItem(focusMenu, lang, "TrayQuick5m", 5);
        AddQuickPresetMenuItem(focusMenu, lang, "TrayQuick10m", 10);
        AddQuickPresetMenuItem(focusMenu, lang, "TrayQuick15m", 15);
        AddQuickPresetMenuItem(focusMenu, lang, "TrayQuick30m", 30);

        Forms.ToolStripMenuItem customReminder = new(Localizer.Get(lang, "TrayQuickCustom"));
        customReminder.Click += (_, _) => OpenQuickReminderDialog();
        focusMenu.DropDownItems.Add(customReminder);

        _menu.Items.Add(focusMenu);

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

    private void AddQuickPresetMenuItem(Forms.ToolStripMenuItem parent, AppLanguage lang, string key, int minutes)
    {
        Forms.ToolStripMenuItem item = new(Localizer.Get(lang, key));
        item.Click += (_, _) => _host.StartQuickReminder(minutes);
        parent.DropDownItems.Add(item);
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
        _notifyIcon.Dispose();
        _menu.Dispose();
        _ownedIcon?.Dispose();
        _ownedIcon = null;
    }
}
