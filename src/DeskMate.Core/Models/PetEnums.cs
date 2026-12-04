namespace DeskMate.Core.Models;

/// <summary>
/// High-level behavioral state of the desktop pet finite state machine.
/// </summary>
public enum PetState
{
    /// <summary>Standing and breathing/blinking calmly.</summary>
    Idle = 0,

    /// <summary>Walking horizontally along the active surface.</summary>
    Walk = 1,

    /// <summary>Sitting and resting on the surface.</summary>
    Sit = 2,

    /// <summary>Sleeping with low animation cadence.</summary>
    Sleep = 3,

    /// <summary>Celebrating or reacting positively to clicks/petting.</summary>
    Happy = 4,

    /// <summary>Startled reaction (e.g., woken abruptly).</summary>
    Surprised = 5,

    /// <summary>Being dragged by the user's cursor.</summary>
    Drag = 6,

    /// <summary>Falling under gravity toward the taskbar/floor.</summary>
    Fall = 7,

    /// <summary>Performing an expressive character-specific trick or stretch.</summary>
    Action = 8,

    /// <summary>Waving to draw attention (such as a break reminder).</summary>
    Wave = 9,

    /// <summary>Climbing vertically along a monitor or window edge.</summary>
    Climb = 10
}

/// <summary>
/// Determines whether the pet roams freely or remains anchored to a user-chosen spot.
/// </summary>
public enum MovementMode
{
    /// <summary>Pet autonomously walks, sits, performs tricks, and sleeps.</summary>
    FreeRoam = 0,

    /// <summary>Pet remains stationary at its pinned location unless interacted with or dragged.</summary>
    Pinned = 1
}

/// <summary>
/// Controls how frequently the pet performs walks, climbs, and special animations versus resting.
/// </summary>
public enum ActivityFrequency
{
    /// <summary>Balanced cadence of movement, rest, climbing, and special animations.</summary>
    Balanced = 0,

    /// <summary>Calmer companion that sits and sleeps more often.</summary>
    Relaxed = 1,

    /// <summary>Playful companion that frequently walks, climbs, and triggers special animations.</summary>
    Lively = 2
}

/// <summary>
/// Interpolation hint when scaling character sprite frames.
/// </summary>
public enum RenderHint
{
    /// <summary>High-quality bilinear/bicubic smoothing for cel-shaded or vector-style art.</summary>
    Smooth = 0,

    /// <summary>Crisp nearest-neighbor scaling to preserve sharp pixel art edges.</summary>
    Pixel = 1
}

/// <summary>
/// Supported UI and offline dialogue languages.
/// </summary>
public enum AppLanguage
{
    /// <summary>Vietnamese.</summary>
    Vi = 0,

    /// <summary>English.</summary>
    En = 1
}

/// <summary>
/// Semantic dialogue categories triggered by user actions or timers.
/// </summary>
public enum DialogueCategory
{
    /// <summary>Initial greeting or morning/afternoon/evening hello.</summary>
    Greet = 0,

    /// <summary>Single click interaction.</summary>
    Click = 1,

    /// <summary>Double click or mouse petting interaction.</summary>
    Pet = 2,

    /// <summary>Reaction when picked up.</summary>
    Drag = 3,

    /// <summary>Spontaneous idle chatter.</summary>
    Idle = 4,

    /// <summary>Break reminder prompt.</summary>
    BreakReminder = 5
}

/// <summary>
/// Distinct ways the pet physically interacts with the OS mouse cursor.
/// </summary>
public enum CursorInteractionStyle
{
    /// <summary>Not currently interacting with the cursor.</summary>
    None = 0,

    /// <summary>Pet holds and drags/carries the cursor along while walking.</summary>
    Carry = 1,

    /// <summary>Pet briefly shoves the cursor forward so it glides on momentum while the pet watches.</summary>
    ShoveSlide = 2,

    /// <summary>Pet grabs and flings the cursor on a gravity arc bouncing across the work area.</summary>
    ThrowArc = 3
}
