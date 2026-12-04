using DeskMate.Core.Models;

namespace DeskMate.Core.Engine;

/// <summary>
/// Advances sprite clip frame indices deterministically without per-tick heap allocations.
/// </summary>
public sealed class AnimationPlayer
{
    private double _elapsedInClip;
    private AnimationClipDefinition _currentClip = new();

    /// <summary>Active clip key (e.g. "idle", "walk").</summary>
    public string CurrentClipKey { get; private set; } = "idle";

    /// <summary>Zero-based frame index within the active clip.</summary>
    public int CurrentFrameIndex { get; private set; }

    /// <summary>Zero-based sheet column for the current frame.</summary>
    public int CurrentColumn => _currentClip.ColStart + CurrentFrameIndex;

    /// <summary>Zero-based sheet row for the current frame.</summary>
    public int CurrentRow => _currentClip.Row;

    /// <summary>Relative sheet path for the active clip.</summary>
    public string CurrentSheet => _currentClip.Sheet;

    /// <summary>Whether horizontal mirroring is allowed on the active clip.</summary>
    public bool AllowFlipX => _currentClip.AllowFlipX;

    /// <summary>Whether the active clip loops continuously.</summary>
    public bool CurrentClipLoops => _currentClip.Loop;

    /// <summary>Natural duration of one cycle of the active clip in seconds.</summary>
    public double CurrentClipNaturalDurationSeconds => _currentClip.NaturalDurationSeconds;

    /// <summary>Target playback cadence in frames per second.</summary>
    public double CurrentFps
    {
        get
        {
            if (_currentClip.FrameDurationsMs is { Count: > 0 } durations && durations.Count == Math.Max(1, _currentClip.Frames))
            {
                int minMs = int.MaxValue;
                for (int i = 0; i < durations.Count; i++)
                {
                    int clamped = Math.Clamp(durations[i], 10, 10000);
                    if (clamped < minMs)
                    {
                        minMs = clamped;
                    }
                }

                return Math.Clamp(1000.0 / Math.Max(16, minMs), 4.0, 60.0);
            }

            return Math.Clamp(double.IsFinite(_currentClip.Fps) ? _currentClip.Fps : 8.0, 0.5, 60.0);
        }
    }

    /// <summary>True once a non-looping clip has reached its final frame and finished its display window.</summary>
    public bool IsOneShotCompleted { get; private set; }

    /// <summary>
    /// Selects a clip matching <paramref name="preferredKey"/>, falling back to <paramref name="fallbackKey"/> or "idle".
    /// </summary>
    public void SetClip(CharacterManifest manifest, string preferredKey, string fallbackKey = "idle", bool forceRestart = false)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        string resolvedKey = preferredKey;
        if (!manifest.Animations.TryGetValue(preferredKey, out AnimationClipDefinition? clip))
        {
            if (manifest.Animations.TryGetValue(fallbackKey, out AnimationClipDefinition? fallbackClip))
            {
                resolvedKey = fallbackKey;
                clip = fallbackClip;
            }
            else if (manifest.Animations.TryGetValue("idle", out AnimationClipDefinition? idleClip))
            {
                resolvedKey = "idle";
                clip = idleClip;
            }
            else
            {
                clip = new AnimationClipDefinition();
                resolvedKey = "idle";
            }
        }

        if (!forceRestart && string.Equals(CurrentClipKey, resolvedKey, StringComparison.OrdinalIgnoreCase) && ReferenceEquals(_currentClip, clip))
        {
            return;
        }

        CurrentClipKey = resolvedKey;
        _currentClip = clip;
        _elapsedInClip = 0;
        CurrentFrameIndex = 0;
        IsOneShotCompleted = false;
    }

    /// <summary>
    /// Advances clip playback by <paramref name="dtSeconds"/> scaled by <paramref name="speedMultiplier"/>.
    /// Returns true if the active frame index changed.
    /// </summary>
    public bool Advance(double dtSeconds, double speedMultiplier = 1.0)
    {
        if (!double.IsFinite(dtSeconds) || dtSeconds <= 0)
        {
            return false;
        }

        double safeScale = Math.Clamp(double.IsFinite(speedMultiplier) ? speedMultiplier : 1.0, 0.25, 3.5);
        double clampedDt = Math.Min(dtSeconds * safeScale, 0.40);
        int frameCount = Math.Max(1, _currentClip.Frames);
        int previousFrame = CurrentFrameIndex;

        if (_currentClip.FrameDurationsMs is { Count: > 0 } durations && durations.Count == frameCount)
        {
            AdvanceVariableDurations(clampedDt, frameCount, durations);
            return CurrentFrameIndex != previousFrame;
        }

        double fps = Math.Clamp(_currentClip.Fps, 0.5, 60.0);
        double frameDuration = 1.0 / fps;

        _elapsedInClip += clampedDt;
        int rawFrame = (int)(_elapsedInClip / frameDuration);

        if (_currentClip.Loop)
        {
            CurrentFrameIndex = rawFrame % frameCount;
            double totalLoopDuration = frameCount * frameDuration;
            if (_elapsedInClip >= totalLoopDuration)
            {
                _elapsedInClip %= totalLoopDuration;
            }
        }
        else
        {
            if (rawFrame >= frameCount)
            {
                CurrentFrameIndex = frameCount - 1;
                IsOneShotCompleted = true;
            }
            else
            {
                CurrentFrameIndex = rawFrame;
            }
        }

        return CurrentFrameIndex != previousFrame;
    }

    private void AdvanceVariableDurations(double clampedDt, int frameCount, IReadOnlyList<int> durationsMs)
    {
        double totalDuration = 0;
        for (int i = 0; i < frameCount; i++)
        {
            totalDuration += Math.Clamp(durationsMs[i], 10, 10000) / 1000.0;
        }

        if (totalDuration <= 0.001)
        {
            CurrentFrameIndex = 0;
            return;
        }

        _elapsedInClip += clampedDt;
        if (_currentClip.Loop)
        {
            if (_elapsedInClip >= totalDuration)
            {
                _elapsedInClip %= totalDuration;
            }
        }
        else if (_elapsedInClip >= totalDuration)
        {
            CurrentFrameIndex = frameCount - 1;
            IsOneShotCompleted = true;
            return;
        }

        double cursor = 0;
        for (int i = 0; i < frameCount; i++)
        {
            cursor += Math.Clamp(durationsMs[i], 10, 10000) / 1000.0;
            if (_elapsedInClip < cursor)
            {
                CurrentFrameIndex = i;
                return;
            }
        }

        CurrentFrameIndex = frameCount - 1;
    }
}
