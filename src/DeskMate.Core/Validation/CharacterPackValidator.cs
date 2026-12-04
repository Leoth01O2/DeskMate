using System.Text.RegularExpressions;
using DeskMate.Core.Models;

namespace DeskMate.Core.Validation;

/// <summary>
/// Validates character pack manifests and enforces safe file path confinement.
/// </summary>
public static partial class CharacterPackValidator
{
    /// <summary>Maximum allowed sprite sheet dimension in pixels (anti-PNG-bomb guard).</summary>
    public const int MaxSheetDimension = 8192;

    /// <summary>Maximum allowed single frame dimension in pixels.</summary>
    public const int MaxFrameDimension = 1024;

    /// <summary>Minimum allowed single frame dimension in pixels.</summary>
    public const int MinFrameDimension = 16;

    [GeneratedRegex("^[a-z0-9][a-z0-9-_]{1,63}$", RegexOptions.Compiled)]
    private static partial Regex ValidIdRegex();

    /// <summary>
    /// Validates a parsed <see cref="CharacterManifest"/> and resolves safe paths relative to <paramref name="packRootDirectory"/>.
    /// </summary>
    public static ValidationResult Validate(
        CharacterManifest? manifest,
        string packRootDirectory,
        Func<string, (int Width, int Height)?>? imageDimensionsProbe = null)
    {
        List<string> errors = [];

        if (manifest is null)
        {
            errors.Add("Manifest JSON is null or malformed.");
            return new ValidationResult(false, errors, null);
        }

        if (manifest.SchemaVersion != 1)
        {
            errors.Add($"Unsupported schemaVersion '{manifest.SchemaVersion}'. Expected 1.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Id) || !ValidIdRegex().IsMatch(manifest.Id))
        {
            errors.Add($"Invalid character id '{manifest.Id}'. Must match ^[a-z0-9][a-z0-9-_]{{1,63}}$.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
        {
            errors.Add("Character name is required.");
        }

        if (manifest.FrameWidth < MinFrameDimension || manifest.FrameWidth > MaxFrameDimension ||
            manifest.FrameHeight < MinFrameDimension || manifest.FrameHeight > MaxFrameDimension)
        {
            errors.Add($"Frame dimensions ({manifest.FrameWidth}x{manifest.FrameHeight}) must be within {MinFrameDimension}..{MaxFrameDimension}.");
        }

        if (manifest.DefaultScale is < 0.2 or > 3.0 || !double.IsFinite(manifest.DefaultScale))
        {
            errors.Add("defaultScale must be a finite value between 0.2 and 3.0.");
        }

        if (!double.IsFinite(manifest.Anchor.X) || !double.IsFinite(manifest.Anchor.Y) ||
            manifest.Anchor.X is < 0.0 or > 1.0 || manifest.Anchor.Y is < 0.0 or > 1.0)
        {
            errors.Add("anchor.x and anchor.y must be finite values within [0.0, 1.0].");
        }

        if (manifest.Animations is null || !manifest.Animations.ContainsKey("idle"))
        {
            errors.Add("Animations dictionary must define at least an 'idle' clip.");
            return new ValidationResult(false, errors, null);
        }

        if (manifest.Specials is { Count: > 0 })
        {
            foreach (string specialKey in manifest.Specials)
            {
                if (string.IsNullOrWhiteSpace(specialKey))
                {
                    errors.Add("Special animation key in 'specials' cannot be empty.");
                }
                else if (!manifest.Animations.ContainsKey(specialKey))
                {
                    errors.Add($"Special animation '{specialKey}' is listed in 'specials' but missing from animations.");
                }
            }
        }

        string fullRoot = Path.GetFullPath(packRootDirectory);
        string? resolvedPreview = null;
        if (!string.IsNullOrWhiteSpace(manifest.Preview))
        {
            if (!TryResolveConfinedPath(fullRoot, manifest.Preview, out resolvedPreview))
            {
                errors.Add($"Preview path '{manifest.Preview}' escapes the character directory.");
            }
        }

        Dictionary<string, (int Width, int Height)> probedSheets = new(StringComparer.OrdinalIgnoreCase);

        foreach ((string key, AnimationClipDefinition? clip) in manifest.Animations)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                errors.Add("Animation clip key cannot be empty.");
                continue;
            }

            if (clip is null)
            {
                errors.Add($"Animation '{key}' definition cannot be null.");
                continue;
            }

            if (clip.Frames < 1 || clip.Frames > 128)
            {
                errors.Add($"Animation '{key}' frames ({clip.Frames}) must be between 1 and 128.");
            }

            if (clip.Fps is < 0.5 or > 60 || !double.IsFinite(clip.Fps))
            {
                errors.Add($"Animation '{key}' fps ({clip.Fps}) must be between 0.5 and 60.");
            }

            if (clip.Row < 0 || clip.ColStart < 0)
            {
                errors.Add($"Animation '{key}' row/colStart cannot be negative.");
            }

            if (clip.FrameDurationsMs is { Count: > 0 })
            {
                if (clip.FrameDurationsMs.Count != clip.Frames)
                {
                    errors.Add($"Animation '{key}' frameDurationsMs count ({clip.FrameDurationsMs.Count}) must match frames ({clip.Frames}).");
                }
                else if (clip.FrameDurationsMs.Any(static ms => ms < 10 || ms > 10000))
                {
                    errors.Add($"Animation '{key}' frameDurationsMs entries must be between 10 and 10000 ms.");
                }
            }

            if (!TryResolveConfinedPath(fullRoot, clip.Sheet, out string? resolvedSheet))
            {
                errors.Add($"Animation '{key}' sheet path '{clip.Sheet}' escapes the character directory.");
                continue;
            }

            if (imageDimensionsProbe is not null)
            {
                if (!probedSheets.TryGetValue(resolvedSheet, out (int Width, int Height) dims))
                {
                    (int Width, int Height)? probed = imageDimensionsProbe(resolvedSheet);
                    if (probed is null)
                    {
                        errors.Add($"Animation '{key}' sheet '{clip.Sheet}' could not be read as a valid image.");
                        continue;
                    }

                    dims = probed.Value;
                    probedSheets[resolvedSheet] = dims;
                }

                if (dims.Width <= 0 || dims.Height <= 0 || dims.Width > MaxSheetDimension || dims.Height > MaxSheetDimension)
                {
                    errors.Add($"Sheet '{clip.Sheet}' dimensions ({dims.Width}x{dims.Height}) exceed safe limit {MaxSheetDimension}x{MaxSheetDimension}.");
                    continue;
                }

                int requiredWidth = (clip.ColStart + clip.Frames) * manifest.FrameWidth;
                int requiredHeight = (clip.Row + 1) * manifest.FrameHeight;
                if (requiredWidth > dims.Width || requiredHeight > dims.Height)
                {
                    errors.Add($"Animation '{key}' requires {requiredWidth}x{requiredHeight} px, but '{clip.Sheet}' is {dims.Width}x{dims.Height} px.");
                }
            }
        }

        if (errors.Count > 0)
        {
            return new ValidationResult(false, errors, null);
        }

        CharacterPackDescriptor descriptor = new(manifest, fullRoot, resolvedPreview);
        return new ValidationResult(true, errors, descriptor);
    }

    /// <summary>
    /// Resolves a relative asset path strictly inside <paramref name="packRootFullPath"/>.
    /// Rejects rooted paths, drive prefixes, null bytes, and parent-directory traversal.
    /// </summary>
    public static bool TryResolveConfinedPath(string packRootFullPath, string? relativePath, out string resolvedFullPath)
    {
        resolvedFullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath.IndexOf('\0') >= 0)
        {
            return false;
        }

        if (Path.IsPathRooted(relativePath))
        {
            return false;
        }

        string rootWithSep = packRootFullPath.EndsWith(Path.DirectorySeparatorChar)
            ? packRootFullPath
            : packRootFullPath + Path.DirectorySeparatorChar;

        string candidate = Path.GetFullPath(Path.Combine(rootWithSep, relativePath));
        if (!candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        resolvedFullPath = candidate;
        return true;
    }
}

/// <summary>
/// Outcome of validating a character pack.
/// </summary>
public sealed record ValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    CharacterPackDescriptor? Descriptor);
