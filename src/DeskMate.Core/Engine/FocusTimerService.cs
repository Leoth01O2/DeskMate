namespace DeskMate.Core.Engine;

/// <summary>
/// Active mode for the Quick Reminder and Mini Pomodoro timer service.
/// </summary>
public enum FocusTimerMode
{
    /// <summary>No quick reminder or Pomodoro timer is currently active.</summary>
    None = 0,

    /// <summary>One-shot countdown timer with optional user note.</summary>
    QuickReminder = 1,

    /// <summary>Pomodoro work focus interval.</summary>
    PomodoroFocus = 2,

    /// <summary>Pomodoro rest interval following a focus block.</summary>
    PomodoroBreak = 3
}

/// <summary>
/// Event type emitted when a focus or quick reminder timer reaches zero.
/// </summary>
public enum FocusTimerEventKind
{
    /// <summary>A user-scheduled quick reminder became due.</summary>
    QuickReminderDue = 0,

    /// <summary>A Pomodoro focus work session finished.</summary>
    PomodoroFocusCompleted = 1,

    /// <summary>A Pomodoro break interval finished.</summary>
    PomodoroBreakCompleted = 2
}

/// <summary>
/// Notification payload emitted when <see cref="FocusTimerService"/> finishes an interval.
/// </summary>
public sealed record FocusTimerEvent(
    FocusTimerEventKind Kind,
    int DurationMinutes,
    string? Label,
    int CompletedPomodoros);

/// <summary>
/// Immutable UI/diagnostics view of <see cref="FocusTimerService"/>.
/// </summary>
public sealed record FocusTimerSnapshot(
    FocusTimerMode Mode,
    bool IsPaused,
    double RemainingSeconds,
    int TotalMinutes,
    string? Label,
    int CompletedPomodoros)
{
    /// <summary>True when either a quick reminder or Pomodoro phase is running or paused.</summary>
    public bool IsActive => Mode != FocusTimerMode.None;
}

/// <summary>
/// Manages one-shot Quick Reminders and cyclic 25m/5m Mini Pomodoro sessions independently of periodic Break Reminders.
/// </summary>
public sealed class FocusTimerService
{
    private double _remainingSeconds;
    private int _configuredMinutes;
    private int _pomodoroFocusMinutes = 25;
    private int _pomodoroBreakMinutes = 5;
    private string? _label;

    /// <summary>Current timer mode.</summary>
    public FocusTimerMode Mode { get; private set; } = FocusTimerMode.None;

    /// <summary>Whether the active timer is paused.</summary>
    public bool IsPaused { get; private set; }

    /// <summary>Number of completed Pomodoro focus blocks in the current session.</summary>
    public int CompletedPomodoros { get; private set; }

    /// <summary>Returns the current state snapshot.</summary>
    public FocusTimerSnapshot GetSnapshot() => new(
        Mode,
        IsPaused,
        Mode == FocusTimerMode.None ? 0.0 : Math.Max(0.0, _remainingSeconds),
        _configuredMinutes,
        _label,
        CompletedPomodoros);

    /// <summary>Starts a one-shot quick reminder in minutes [1..240] with an optional label.</summary>
    public void StartQuickReminder(int minutes, string? label = null)
    {
        int clamped = Math.Clamp(minutes, 1, 240);
        Mode = FocusTimerMode.QuickReminder;
        IsPaused = false;
        _configuredMinutes = clamped;
        _remainingSeconds = clamped * 60.0;
        _label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
    }

    /// <summary>Starts a Mini Pomodoro focus session (defaults to 25m focus / 5m break).</summary>
    public void StartPomodoro(int focusMinutes = 25, int breakMinutes = 5)
    {
        _pomodoroFocusMinutes = Math.Clamp(focusMinutes, 5, 90);
        _pomodoroBreakMinutes = Math.Clamp(breakMinutes, 1, 30);
        Mode = FocusTimerMode.PomodoroFocus;
        IsPaused = false;
        _configuredMinutes = _pomodoroFocusMinutes;
        _remainingSeconds = _pomodoroFocusMinutes * 60.0;
        _label = null;
    }

    /// <summary>Starts the Pomodoro short rest phase.</summary>
    public void StartPomodoroBreak(int? breakMinutes = null)
    {
        if (breakMinutes.HasValue)
        {
            _pomodoroBreakMinutes = Math.Clamp(breakMinutes.Value, 1, 30);
        }

        Mode = FocusTimerMode.PomodoroBreak;
        IsPaused = false;
        _configuredMinutes = _pomodoroBreakMinutes;
        _remainingSeconds = _pomodoroBreakMinutes * 60.0;
        _label = null;
    }

    /// <summary>Pauses or resumes the active timer, returning the new pause state.</summary>
    public bool TogglePause()
    {
        if (Mode == FocusTimerMode.None)
        {
            return false;
        }

        IsPaused = !IsPaused;
        return IsPaused;
    }

    /// <summary>Defers an active or just-completed quick reminder by the given minutes (default 5).</summary>
    public void SnoozeQuickReminder(int minutes = 5, string? fallbackLabel = null)
    {
        int clamped = Math.Clamp(minutes, 1, 60);
        string? note = _label ?? fallbackLabel;
        StartQuickReminder(clamped, note);
    }

    /// <summary>Stops any active quick reminder or Pomodoro session.</summary>
    public void Stop()
    {
        Mode = FocusTimerMode.None;
        IsPaused = false;
        _remainingSeconds = 0.0;
        _configuredMinutes = 0;
        _label = null;
    }

    /// <summary>
    /// Advances the timer using clamped delta seconds and returns a completion event once when time elapses.
    /// </summary>
    public FocusTimerEvent? Tick(double dtSeconds)
    {
        if (Mode == FocusTimerMode.None || IsPaused || !double.IsFinite(dtSeconds) || dtSeconds <= 0)
        {
            return null;
        }

        double safeDt = Math.Clamp(dtSeconds, 0.0, 1.0);
        _remainingSeconds -= safeDt;
        if (_remainingSeconds > 0.0)
        {
            return null;
        }

        FocusTimerMode finishedMode = Mode;
        int duration = _configuredMinutes;
        string? finishedLabel = _label;

        Mode = FocusTimerMode.None;
        IsPaused = false;
        _remainingSeconds = 0.0;

        return finishedMode switch
        {
            FocusTimerMode.QuickReminder => new FocusTimerEvent(
                FocusTimerEventKind.QuickReminderDue,
                duration,
                finishedLabel,
                CompletedPomodoros),
            FocusTimerMode.PomodoroFocus => FinishPomodoroFocus(duration),
            FocusTimerMode.PomodoroBreak => new FocusTimerEvent(
                FocusTimerEventKind.PomodoroBreakCompleted,
                duration,
                null,
                CompletedPomodoros),
            _ => null
        };
    }

    private FocusTimerEvent FinishPomodoroFocus(int duration)
    {
        CompletedPomodoros++;
        return new FocusTimerEvent(
            FocusTimerEventKind.PomodoroFocusCompleted,
            duration,
            null,
            CompletedPomodoros);
    }
}
