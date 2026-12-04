namespace DeskMate.Core.Engine;

/// <summary>
/// Tracks work duration cleanly and fires configurable offline break reminders.
/// </summary>
public sealed class BreakReminderService
{
    private double _elapsedSeconds;
    private double _snoozeRemainingSeconds;
    private bool _isAwaitingAck;

    /// <summary>Whether break reminders are active.</summary>
    public bool Enabled { get; private set; } = true;

    /// <summary>Configured reminder interval in minutes [5..180].</summary>
    public int IntervalMinutes { get; private set; } = 45;

    /// <summary>Whether long OS sleep resets the work counter.</summary>
    public bool ResetOnSleep { get; private set; } = true;

    /// <summary>Seconds remaining until the next break reminder (0 when awaiting dismissal).</summary>
    public double SecondsUntilNextReminder
    {
        get
        {
            if (!Enabled)
            {
                return 0;
            }

            if (_snoozeRemainingSeconds > 0)
            {
                return _snoozeRemainingSeconds;
            }

            if (_isAwaitingAck)
            {
                return 0;
            }

            return Math.Max(0, (IntervalMinutes * 60.0) - _elapsedSeconds);
        }
    }

    /// <summary>Applies updated user preferences.</summary>
    public void Configure(bool enabled, int intervalMinutes, bool resetOnSleep)
    {
        int clampedMinutes = Math.Clamp(intervalMinutes, 5, 180);
        bool intervalChanged = clampedMinutes != IntervalMinutes;

        Enabled = enabled;
        IntervalMinutes = clampedMinutes;
        ResetOnSleep = resetOnSleep;

        if (!Enabled)
        {
            _isAwaitingAck = false;
            _snoozeRemainingSeconds = 0;
            _elapsedSeconds = 0;
            return;
        }

        if (intervalChanged && _elapsedSeconds >= IntervalMinutes * 60.0)
        {
            _elapsedSeconds = 0;
        }
    }

    /// <summary>
    /// Advances elapsed work time with a clamped tick delta.
    /// Returns true on the tick the reminder becomes due.
    /// </summary>
    public bool Tick(double dtSeconds)
    {
        if (!Enabled || !double.IsFinite(dtSeconds) || dtSeconds <= 0 || _isAwaitingAck)
        {
            return false;
        }

        // Guard against unexpected timer stalls or sleep wakeups.
        double safeDt = Math.Min(dtSeconds, 1.0);

        if (_snoozeRemainingSeconds > 0)
        {
            _snoozeRemainingSeconds -= safeDt;
            if (_snoozeRemainingSeconds <= 0)
            {
                _snoozeRemainingSeconds = 0;
                _isAwaitingAck = true;
                return true;
            }

            return false;
        }

        _elapsedSeconds += safeDt;
        if (_elapsedSeconds >= IntervalMinutes * 60.0)
        {
            _elapsedSeconds = IntervalMinutes * 60.0;
            _isAwaitingAck = true;
            return true;
        }

        return false;
    }

    /// <summary>Marks the current break prompt as completed and restarts the interval.</summary>
    public void AcknowledgeAndReset()
    {
        _isAwaitingAck = false;
        _snoozeRemainingSeconds = 0;
        _elapsedSeconds = 0;
    }

    /// <summary>Defers the reminder by <paramref name="minutes"/> minutes.</summary>
    public void Snooze(int minutes = 5)
    {
        _isAwaitingAck = false;
        _snoozeRemainingSeconds = Math.Clamp(minutes, 1, 60) * 60.0;
    }

    /// <summary>Handles OS resume after sleep/hibernate.</summary>
    public void OnSystemResume(TimeSpan approximateSleepDuration)
    {
        if (!Enabled || !ResetOnSleep)
        {
            return;
        }

        // If the user rested for at least 3 minutes while sleeping/away, start a fresh work session.
        if (approximateSleepDuration >= TimeSpan.FromMinutes(3))
        {
            AcknowledgeAndReset();
        }
    }
}
