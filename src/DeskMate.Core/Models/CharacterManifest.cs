using System.Text.Json.Serialization;

namespace DeskMate.Core.Models;

/// <summary>
/// Schema v1 definition for an external or built-in character pack.
/// </summary>
public sealed class CharacterManifest
{
    /// <summary>Schema version (must be 1).</summary>
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Stable identifier matching folder slug (lowercase alphanumeric, hyphen, underscore).</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>Localized or display name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Pack author.</summary>
    [JsonPropertyName("author")]
    public string Author { get; set; } = "DeskMate";

    /// <summary>Semantic version string.</summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    /// <summary>Short Vietnamese description.</summary>
    [JsonPropertyName("descriptionVi")]
    public string DescriptionVi { get; set; } = string.Empty;

    /// <summary>Short English description.</summary>
    [JsonPropertyName("descriptionEn")]
    public string DescriptionEn { get; set; } = string.Empty;

    /// <summary>Scaling filter mode: smooth or pixel.</summary>
    [JsonPropertyName("renderHint")]
    public string RenderHintName { get; set; } = "smooth";

    /// <summary>Width of a single sprite frame in pixels.</summary>
    [JsonPropertyName("frameWidth")]
    public int FrameWidth { get; set; } = 256;

    /// <summary>Height of a single sprite frame in pixels.</summary>
    [JsonPropertyName("frameHeight")]
    public int FrameHeight { get; set; } = 256;

    /// <summary>Default display scale multiplier at 100% DPI.</summary>
    [JsonPropertyName("defaultScale")]
    public double DefaultScale { get; set; } = 0.65;

    /// <summary>Anchor point defining where the character touches the floor/taskbar.</summary>
    [JsonPropertyName("anchor")]
    public ManifestAnchor Anchor { get; set; } = new();

    /// <summary>Optional preview image relative path; defaults to first idle frame if omitted.</summary>
    [JsonPropertyName("preview")]
    public string? Preview { get; set; }

    /// <summary>Map of state keys (idle, walk, walkLeft, sit, sleep, happy, surprised, drag, fall, action, wave, climb, climbLeft, special_*) to clip definitions.</summary>
    [JsonPropertyName("animations")]
    public Dictionary<string, AnimationClipDefinition> Animations { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional ordered list of special animation clip keys in <see cref="Animations"/> to pick randomly during autonomous or interactive tricks.</summary>
    [JsonPropertyName("specials")]
    public List<string>? Specials { get; set; }

    /// <summary>Optional localized offline dialogue pools keyed by language code (vi, en).</summary>
    [JsonPropertyName("dialogues")]
    public Dictionary<string, CharacterDialogueSet> Dialogues { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Resolved strongly-typed render hint.</summary>
    [JsonIgnore]
    public RenderHint RenderHint => string.Equals(RenderHintName, "pixel", StringComparison.OrdinalIgnoreCase)
        ? RenderHint.Pixel
        : RenderHint.Smooth;

    /// <summary>
    /// Checks without heap allocations whether the manifest provides at least one special or action clip.
    /// </summary>
    public bool HasAnySpecialClip()
    {
        if (Animations.Count == 0)
        {
            return false;
        }

        if (Specials is { Count: > 0 })
        {
            for (int i = 0; i < Specials.Count; i++)
            {
                string key = Specials[i];
                if (!string.IsNullOrWhiteSpace(key) && Animations.ContainsKey(key))
                {
                    return true;
                }
            }
        }

        if (Animations.ContainsKey("action"))
        {
            return true;
        }

        foreach (string key in Animations.Keys)
        {
            if (key.StartsWith("special", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves valid special animation clip keys for random playback.
    /// Uses <see cref="Specials"/> when specified, or discovers <c>action</c> and <c>special*</c> keys automatically.
    /// </summary>
    public IReadOnlyList<string> GetSpecialClipKeys()
    {
        if (Animations.Count == 0)
        {
            return [];
        }

        List<string> keys = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        if (Specials is { Count: > 0 })
        {
            foreach (string rawKey in Specials)
            {
                if (!string.IsNullOrWhiteSpace(rawKey) && Animations.ContainsKey(rawKey) && seen.Add(rawKey))
                {
                    keys.Add(rawKey);
                }
            }

            if (keys.Count > 0)
            {
                return keys;
            }
        }

        if (Animations.ContainsKey("action") && seen.Add("action"))
        {
            keys.Add("action");
        }

        foreach (string key in Animations.Keys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (key.StartsWith("special", StringComparison.OrdinalIgnoreCase) && seen.Add(key))
            {
                keys.Add(key);
            }
        }

        return keys;
    }
}

/// <summary>
/// JSON-serializable anchor coordinates.
/// </summary>
public sealed class ManifestAnchor
{
    /// <summary>Horizontal normalized anchor [0..1].</summary>
    [JsonPropertyName("x")]
    public double X { get; set; } = 0.5;

    /// <summary>Vertical normalized anchor [0..1].</summary>
    [JsonPropertyName("y")]
    public double Y { get; set; } = 0.94;
}

/// <summary>
/// Definition of one animation clip inside a sprite sheet.
/// </summary>
public sealed class AnimationClipDefinition
{
    /// <summary>Relative path to the PNG sprite sheet file inside the character directory.</summary>
    [JsonPropertyName("sheet")]
    public string Sheet { get; set; } = "sheet.png";

    /// <summary>Zero-based row index inside the sprite sheet.</summary>
    [JsonPropertyName("row")]
    public int Row { get; set; }

    /// <summary>Zero-based starting column index inside the sprite sheet.</summary>
    [JsonPropertyName("colStart")]
    public int ColStart { get; set; }

    /// <summary>Total frame count in the clip.</summary>
    [JsonPropertyName("frames")]
    public int Frames { get; set; } = 1;

    /// <summary>Playback speed in frames per second.</summary>
    [JsonPropertyName("fps")]
    public double Fps { get; set; } = 8;

    /// <summary>Whether the clip loops continuously.</summary>
    [JsonPropertyName("loop")]
    public bool Loop { get; set; } = true;

    /// <summary>Whether mirroring horizontally when facing left is permitted.</summary>
    [JsonPropertyName("allowFlipX")]
    public bool AllowFlipX { get; set; } = true;

    /// <summary>Optional per-frame display durations in milliseconds (used for variable-cadence GIF imports).</summary>
    [JsonPropertyName("frameDurationsMs")]
    public List<int>? FrameDurationsMs { get; set; }

    /// <summary>Computes the duration of one full playback pass in seconds.</summary>
    [JsonIgnore]
    public double NaturalDurationSeconds
    {
        get
        {
            if (FrameDurationsMs is { Count: > 0 } durations && durations.Count == Frames)
            {
                double totalSeconds = 0;
                for (int i = 0; i < durations.Count; i++)
                {
                    totalSeconds += Math.Clamp(durations[i], 10, 10000) / 1000.0;
                }

                return Math.Max(0.1, totalSeconds);
            }

            double safeFps = Math.Clamp(double.IsFinite(Fps) ? Fps : 8.0, 0.5, 60.0);
            return Math.Max(0.1, Math.Max(1, Frames) / safeFps);
        }
    }
}

/// <summary>
/// Localized dialogue categories for a character pack.
/// </summary>
public sealed class CharacterDialogueSet
{
    /// <summary>Greeting lines.</summary>
    [JsonPropertyName("greet")]
    public List<string> Greet { get; set; } = [];

    /// <summary>Single-click reaction lines.</summary>
    [JsonPropertyName("click")]
    public List<string> Click { get; set; } = [];

    /// <summary>Petting / double-click lines.</summary>
    [JsonPropertyName("pet")]
    public List<string> Pet { get; set; } = [];

    /// <summary>Drag reaction lines.</summary>
    [JsonPropertyName("drag")]
    public List<string> Drag { get; set; } = [];

    /// <summary>Spontaneous idle chatter lines.</summary>
    [JsonPropertyName("idle")]
    public List<string> Idle { get; set; } = [];

    /// <summary>Break reminder lines.</summary>
    [JsonPropertyName("breakReminder")]
    public List<string> BreakReminder { get; set; } = [];
}

/// <summary>
/// Loaded and validated character pack descriptor.
/// </summary>
public sealed record CharacterPackDescriptor(
    CharacterManifest Manifest,
    string RootDirectory,
    string? PreviewFilePath);
