using System.Text.Json.Serialization;

namespace DeskMate.Core.Models;

/// <summary>
/// Persistent user configuration with safe defaults and clamping.
/// </summary>
public sealed class AppSettings
{
    /// <summary>Maximum number of desktop pets active simultaneously (1 primary + 3 extra squad pets).</summary>
    public const int MaxTotalPets = 4;

    /// <summary>Settings schema version for future migrations.</summary>
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 9;

    /// <summary>Identifier of the active character pack.</summary>
    [JsonPropertyName("activeCharacterId")]
    public string ActiveCharacterId { get; set; } = "mochi-cat";

    /// <summary>UI and dialogue language ("vi" or "en").</summary>
    [JsonPropertyName("language")]
    public string LanguageCode { get; set; } = "vi";

    /// <summary>Free roam or pinned stationary mode.</summary>
    [JsonPropertyName("movementMode")]
    public MovementMode MovementMode { get; set; } = MovementMode.FreeRoam;

    /// <summary>Whether a user-chosen coordinate is saved.</summary>
    [JsonPropertyName("hasSavedPosition")]
    public bool HasSavedPosition { get; set; }

    /// <summary>Saved bottom-center X coordinate in physical pixels.</summary>
    [JsonPropertyName("savedX")]
    public double SavedX { get; set; }

    /// <summary>Saved bottom-center Y coordinate in physical pixels.</summary>
    [JsonPropertyName("savedY")]
    public double SavedY { get; set; }

    /// <summary>Character visual scale multiplier [0.35..2.0].</summary>
    [JsonPropertyName("scale")]
    public double Scale { get; set; } = 0.65;

    /// <summary>Overlay opacity [0.35..1.0].</summary>
    [JsonPropertyName("opacity")]
    public double Opacity { get; set; } = 1.0;

    /// <summary>Horizontal walking speed in logical pixels (DIPs) per second.</summary>
    [JsonPropertyName("walkSpeed")]
    public double WalkSpeedDipPerSec { get; set; } = 95.0;

    /// <summary>Upper bound on simulation/rendering FPS [24..120].</summary>
    [JsonPropertyName("maxFps")]
    public int MaxFps { get; set; } = 60;

    /// <summary>Whether the pet falls with gravity when released in mid-air.</summary>
    [JsonPropertyName("enableGravity")]
    public bool EnableGravity { get; set; } = true;

    /// <summary>Whether offline speech bubbles are shown.</summary>
    [JsonPropertyName("enableDialogues")]
    public bool EnableDialogues { get; set; } = true;

    /// <summary>Whether the pet passes all mouse input through to windows underneath.</summary>
    [JsonPropertyName("clickThrough")]
    public bool ClickThrough { get; set; }

    /// <summary>Automatically hides or pauses the pet only when a true borderless fullscreen app covers its monitor.</summary>
    [JsonPropertyName("hideOnFullscreen")]
    public bool HideOnFullscreen { get; set; }

    /// <summary>Whether to launch DeskMate automatically on Windows sign-in.</summary>
    [JsonPropertyName("startWithWindows")]
    public bool StartWithWindows { get; set; }

    /// <summary>Enables periodic offline break/stretch reminders.</summary>
    [JsonPropertyName("breakReminderEnabled")]
    public bool BreakReminderEnabled { get; set; } = true;

    /// <summary>Break reminder interval in minutes [5..180].</summary>
    [JsonPropertyName("breakIntervalMinutes")]
    public int BreakIntervalMinutes { get; set; } = 45;

    /// <summary>Resets the break timer after waking from a long system sleep.</summary>
    [JsonPropertyName("resetBreakOnSleep")]
    public bool ResetBreakOnSleep { get; set; } = true;

    /// <summary>Enables occasional expressive idle tricks/actions.</summary>
    [JsonPropertyName("allowIdleActions")]
    public bool AllowIdleActions { get; set; } = true;

    /// <summary>Allows the pet to climb along the left and right edges of the screen.</summary>
    [JsonPropertyName("allowWallClimb")]
    public bool AllowWallClimb { get; set; } = true;

    /// <summary>Allows the pet to land and walk on top of visible application windows.</summary>
    [JsonPropertyName("perchOnWindows")]
    public bool PerchOnWindows { get; set; } = true;

    /// <summary>Controls how often the pet plays tricks, climbs, or walks versus sitting and sleeping.</summary>
    [JsonPropertyName("activityFrequency")]
    public ActivityFrequency ActivityFrequency { get; set; } = ActivityFrequency.Balanced;

    /// <summary>Enables velocity-sensitive throws, mid-air rotation, screen-edge bouncing, and wall-climb catch.</summary>
    [JsonPropertyName("enableThrowBounce")]
    public bool EnableThrowBounce { get; set; } = true;

    /// <summary>Allows the pet to playfully chase near or dodge fast-swiping mouse cursors.</summary>
    [JsonPropertyName("enableCursorPlay")]
    public bool EnableCursorPlay { get; set; } = true;

    /// <summary>Allows the pet to playfully push or carry the real OS mouse cursor (auto-releases on any user input).</summary>
    [JsonPropertyName("enableCursorControl")]
    public bool EnableCursorControl { get; set; } = true;

    /// <summary>Allows the pet to bounce/tilt subtly in rhythm with active system audio output.</summary>
    [JsonPropertyName("enableAudioVibe")]
    public bool EnableAudioVibe { get; set; } = true;

    /// <summary>Extra companion character IDs rendered concurrently alongside the primary character (max 3).</summary>
    [JsonPropertyName("squadCharacterIds")]
    public List<string> SquadCharacterIds { get; set; } = [];

    /// <summary>Resolved language enum.</summary>
    [JsonIgnore]
    public AppLanguage Language => string.Equals(LanguageCode, "en", StringComparison.OrdinalIgnoreCase)
        ? AppLanguage.En
        : AppLanguage.Vi;

    /// <summary>
    /// Normalizes all numeric fields into valid safe ranges.
    /// </summary>
    public void Normalize()
    {
        if (SchemaVersion < 2)
        {
            if (MaxFps <= 30)
            {
                MaxFps = 60;
            }
            SchemaVersion = 2;
        }

        if (SchemaVersion < 3)
        {
            // Keep pet pinned on the top layer by default instead of hiding behind maximized/fullscreen apps.
            HideOnFullscreen = false;
            SchemaVersion = 3;
        }

        if (SchemaVersion < 4)
        {
            SchemaVersion = 4;
        }

        if (SchemaVersion < 5)
        {
            EnableThrowBounce = true;
            SchemaVersion = 5;
        }

        if (SchemaVersion < 6)
        {
            EnableCursorPlay = true;
            SchemaVersion = 6;
        }

        if (SchemaVersion < 7)
        {
            EnableAudioVibe = true;
            SchemaVersion = 7;
        }

        if (SchemaVersion < 8)
        {
            SquadCharacterIds ??= [];
            SchemaVersion = 8;
        }

        if (SchemaVersion < 9)
        {
            EnableCursorControl = true;
            SchemaVersion = 9;
        }

        SquadCharacterIds = (SquadCharacterIds ?? [])
            .Where(IsSafeCharacterId)
            .Select(static id => id.Trim())
            .Take(MaxTotalPets - 1)
            .ToList();

        if (!Enum.IsDefined(MovementMode))
        {
            MovementMode = MovementMode.FreeRoam;
        }

        if (!Enum.IsDefined(ActivityFrequency))
        {
            ActivityFrequency = ActivityFrequency.Balanced;
        }

        if (!IsSafeCharacterId(ActiveCharacterId))
        {
            ActiveCharacterId = "mochi-cat";
        }
        else
        {
            ActiveCharacterId = ActiveCharacterId.Trim();
        }

        LanguageCode = string.Equals(LanguageCode, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "vi";
        Scale = Math.Clamp(double.IsFinite(Scale) ? Scale : 0.65, 0.35, 2.0);
        Opacity = Math.Clamp(double.IsFinite(Opacity) ? Opacity : 1.0, 0.35, 1.0);
        WalkSpeedDipPerSec = Math.Clamp(double.IsFinite(WalkSpeedDipPerSec) ? WalkSpeedDipPerSec : 95.0, 30.0, 260.0);
        MaxFps = Math.Clamp(MaxFps, 24, 120);
        BreakIntervalMinutes = Math.Clamp(BreakIntervalMinutes, 5, 180);

        if (!double.IsFinite(SavedX))
        {
            SavedX = 0;
            HasSavedPosition = false;
        }

        if (!double.IsFinite(SavedY))
        {
            SavedY = 0;
            HasSavedPosition = false;
        }
    }

    /// <summary>Creates a shallow copy of settings.</summary>
    public AppSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        ActiveCharacterId = ActiveCharacterId,
        LanguageCode = LanguageCode,
        MovementMode = MovementMode,
        HasSavedPosition = HasSavedPosition,
        SavedX = SavedX,
        SavedY = SavedY,
        Scale = Scale,
        Opacity = Opacity,
        WalkSpeedDipPerSec = WalkSpeedDipPerSec,
        MaxFps = MaxFps,
        EnableGravity = EnableGravity,
        EnableDialogues = EnableDialogues,
        ClickThrough = ClickThrough,
        HideOnFullscreen = HideOnFullscreen,
        StartWithWindows = StartWithWindows,
        BreakReminderEnabled = BreakReminderEnabled,
        BreakIntervalMinutes = BreakIntervalMinutes,
        ResetBreakOnSleep = ResetBreakOnSleep,
        AllowIdleActions = AllowIdleActions,
        AllowWallClimb = AllowWallClimb,
        PerchOnWindows = PerchOnWindows,
        ActivityFrequency = ActivityFrequency,
        EnableThrowBounce = EnableThrowBounce,
        EnableCursorPlay = EnableCursorPlay,
        EnableCursorControl = EnableCursorControl,
        EnableAudioVibe = EnableAudioVibe,
        SquadCharacterIds = [.. SquadCharacterIds]
    };

    private static bool IsSafeCharacterId(string? rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return false;
        }

        string trimmed = rawId.Trim();
        return !trimmed.Contains("..", StringComparison.Ordinal) &&
               trimmed.IndexOfAny(['/', '\\', ':', '\0', '*', '?', '"', '<', '>', '|']) < 0;
    }
}
