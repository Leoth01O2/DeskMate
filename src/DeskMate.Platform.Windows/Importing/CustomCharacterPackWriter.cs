using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskMate.Core.Models;
using DeskMate.Core.Validation;
using DeskMate.Platform.Windows.Rendering;

namespace DeskMate.Platform.Windows.Importing;

/// <summary>
/// Input payload for serializing a custom or edited character pack on disk.
/// </summary>
public sealed class CustomCharacterPackRequest
{
    /// <summary>Target folder/character identifier slug.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Display name shown in the character gallery and bubbles.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Author name.</summary>
    public string Author { get; set; } = "User";

    /// <summary>Pack version string.</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>Vietnamese description.</summary>
    public string DescriptionVi { get; set; } = string.Empty;

    /// <summary>English description.</summary>
    public string DescriptionEn { get; set; } = string.Empty;

    /// <summary>Scaling filter hint (Smooth vs Pixel).</summary>
    public RenderHint RenderHint { get; set; } = RenderHint.Smooth;

    /// <summary>Default scale multiplier [0.35..2.0].</summary>
    public double DefaultScale { get; set; } = 0.65;

    /// <summary>Normalized bottom-center anchor Y ratio [0.5..1.0].</summary>
    public double AnchorY { get; set; } = Math.Round(ImportedAnimationClip.FloorPixelY / (double)ImportedAnimationClip.CellSize, 4);

    /// <summary>Animation clips keyed by DeskMate state key (idle, walk, walkLeft, sit, sleep, happy, surprised, drag, fall, action, wave, climb, climbLeft, special_*).</summary>
    public Dictionary<string, ImportedAnimationClip> Clips { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ordered special animation clip keys.</summary>
    public List<string> Specials { get; } = [];

    /// <summary>Localized dialogue pools keyed by language code ("vi", "en").</summary>
    public Dictionary<string, CharacterDialogueSet> Dialogues { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Packs normalized animation clips into sprite atlas PNGs and writes validated <c>character.json</c> manifests.
/// </summary>
public static partial class CustomCharacterPackWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [GeneratedRegex("[^a-z0-9-_]+", RegexOptions.Compiled)]
    private static partial Regex InvalidSlugCharsRegex();

    [GeneratedRegex("[-_]{2,}", RegexOptions.Compiled)]
    private static partial Regex MultiSeparatorRegex();

    /// <summary>
    /// Converts arbitrary user text into a safe folder/manifest slug matching <c>^[a-z0-9][a-z0-9-_]{1,63}$</c>.
    /// </summary>
    public static string SanitizeCharacterId(string? rawNameOrId)
    {
        if (string.IsNullOrWhiteSpace(rawNameOrId))
        {
            return "custom-pet";
        }

        string decomposed = rawNameOrId.Normalize(NormalizationForm.FormD);
        StringBuilder ascii = new(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                ascii.Append(ch switch
                {
                    'đ' => 'd',
                    'Đ' => 'd',
                    _ => char.ToLowerInvariant(ch)
                });
            }
        }

        string replaced = InvalidSlugCharsRegex().Replace(ascii.ToString().Replace(' ', '-'), "-");
        replaced = MultiSeparatorRegex().Replace(replaced, "-").Trim('-', '_');

        if (replaced.Length == 0)
        {
            return "custom-pet";
        }

        if (!char.IsAsciiLetterOrDigit(replaced[0]))
        {
            replaced = "pet-" + replaced;
        }

        if (replaced.Length > 48)
        {
            replaced = replaced[..48].TrimEnd('-', '_');
        }

        if (replaced.Length < 2)
        {
            replaced = (replaced.Length == 1 ? replaced : "pet") + "-pet";
        }

        return replaced;
    }

    /// <summary>
    /// Saves all clips, preview thumbnail, and <c>character.json</c> cleanly into <paramref name="userCharactersDirectory"/>.
    /// </summary>
    public static ValidationResult SavePack(string userCharactersDirectory, CustomCharacterPackRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(userCharactersDirectory))
        {
            throw new ArgumentException("User characters directory is required.", nameof(userCharactersDirectory));
        }

        if (!request.Clips.TryGetValue("idle", out ImportedAnimationClip? idleClip) || idleClip.Frames.Count == 0)
        {
            return new ValidationResult(false, ["An 'idle' animation is required."], null);
        }

        string safeId = SanitizeCharacterId(string.IsNullOrWhiteSpace(request.Id) ? request.Name : request.Id);
        string fullUserRoot = Path.GetFullPath(userCharactersDirectory);
        Directory.CreateDirectory(fullUserRoot);

        if (!CharacterPackValidator.TryResolveConfinedPath(fullUserRoot, safeId, out string packDir))
        {
            return new ValidationResult(false, [$"Character ID '{safeId}' is outside the user characters directory."], null);
        }

        Directory.CreateDirectory(packDir);

        // Remove stale generated sheet chunks if an edited character now has fewer clips.
        foreach (string oldSheet in Directory.EnumerateFiles(packDir, "sheet*.png"))
        {
            File.Delete(oldSheet);
        }

        int maxRowsPerSheet = CharacterPackValidator.MaxSheetDimension / ImportedAnimationClip.CellSize;
        List<KeyValuePair<string, ImportedAnimationClip>> orderedClips = request.Clips
            .Where(kv => kv.Value.Frames.Count > 0)
            .OrderBy(kv => GetClipSortOrder(kv.Key))
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Dictionary<string, AnimationClipDefinition> manifestAnimations = new(StringComparer.OrdinalIgnoreCase);

        for (int chunkStart = 0; chunkStart < orderedClips.Count; chunkStart += maxRowsPerSheet)
        {
            List<KeyValuePair<string, ImportedAnimationClip>> chunk = orderedClips
                .Skip(chunkStart)
                .Take(maxRowsPerSheet)
                .ToList();

            string sheetFileName = chunkStart == 0 ? "sheet.png" : $"sheet_{(chunkStart / maxRowsPerSheet) + 1}.png";
            int cols = Math.Clamp(chunk.Max(kv => kv.Value.Frames.Count), 1, ImportedAnimationClip.MaxFramesPerClip);
            int sheetW = cols * ImportedAnimationClip.CellSize;
            int sheetH = chunk.Count * ImportedAnimationClip.CellSize;

            using Bitmap atlas = new(sheetW, sheetH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(atlas))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceCopy;

                for (int row = 0; row < chunk.Count; row++)
                {
                    (string clipKey, ImportedAnimationClip clip) = chunk[row];
                    int frameCount = Math.Min(clip.Frames.Count, ImportedAnimationClip.MaxFramesPerClip);
                    for (int col = 0; col < frameCount; col++)
                    {
                        g.DrawImage(
                            clip.Frames[col],
                            col * ImportedAnimationClip.CellSize,
                            row * ImportedAnimationClip.CellSize,
                            ImportedAnimationClip.CellSize,
                            ImportedAnimationClip.CellSize);
                    }

                    manifestAnimations[clipKey] = new AnimationClipDefinition
                    {
                        Sheet = sheetFileName,
                        Row = row,
                        ColStart = 0,
                        Frames = frameCount,
                        Fps = Math.Round(Math.Clamp(clip.Fps, 0.5, 60.0), 2),
                        Loop = clip.Loop,
                        AllowFlipX = clip.AllowFlipX,
                        FrameDurationsMs = clip.FrameDurationsMs is { Count: > 0 } durations && durations.Count == frameCount
                            ? durations.Select(ms => Math.Clamp(ms, 10, 10000)).ToList()
                            : null
                    };
                }
            }

            atlas.Save(Path.Combine(packDir, sheetFileName), ImageFormat.Png);
        }

        // Write crisp 160x160 preview thumbnail from frame 0 of idle.
        using (Bitmap previewBmp = new(160, 160, PixelFormat.Format32bppArgb))
        using (Graphics pg = Graphics.FromImage(previewBmp))
        {
            pg.Clear(Color.Transparent);
            pg.InterpolationMode = request.RenderHint == RenderHint.Pixel
                ? InterpolationMode.NearestNeighbor
                : InterpolationMode.HighQualityBicubic;
            pg.DrawImage(idleClip.Frames[0], 0, 0, 160, 160);
            previewBmp.Save(Path.Combine(packDir, "preview.png"), ImageFormat.Png);
        }

        List<string> validSpecials = request.Specials
            .Where(s => !string.IsNullOrWhiteSpace(s) && manifestAnimations.ContainsKey(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        CharacterManifest manifest = new()
        {
            SchemaVersion = 1,
            Id = safeId,
            Name = string.IsNullOrWhiteSpace(request.Name) ? safeId : request.Name.Trim(),
            Author = string.IsNullOrWhiteSpace(request.Author) ? "User" : request.Author.Trim(),
            Version = string.IsNullOrWhiteSpace(request.Version) ? "1.0.0" : request.Version.Trim(),
            DescriptionVi = request.DescriptionVi.Trim(),
            DescriptionEn = request.DescriptionEn.Trim(),
            RenderHintName = request.RenderHint == RenderHint.Pixel ? "pixel" : "smooth",
            FrameWidth = ImportedAnimationClip.CellSize,
            FrameHeight = ImportedAnimationClip.CellSize,
            DefaultScale = Math.Clamp(double.IsFinite(request.DefaultScale) ? request.DefaultScale : 0.65, 0.35, 2.0),
            Anchor = new ManifestAnchor
            {
                X = 0.5,
                Y = Math.Clamp(double.IsFinite(request.AnchorY) ? request.AnchorY : 0.9297, 0.5, 1.0)
            },
            Preview = "preview.png",
            Animations = manifestAnimations,
            Specials = validSpecials.Count > 0 ? validSpecials : null,
            Dialogues = BuildCleanedDialogues(request.Dialogues)
        };

        string json = JsonSerializer.Serialize(manifest, JsonOptions);
        File.WriteAllText(Path.Combine(packDir, "character.json"), json + Environment.NewLine, Encoding.UTF8);

        return CharacterPackValidator.Validate(manifest, packDir, SpriteFrameCache.ProbeImageDimensions);
    }

    /// <summary>
    /// Safely deletes a custom user character pack confined inside <paramref name="userCharactersDirectory"/>.
    /// </summary>
    public static bool DeleteUserPack(string userCharactersDirectory, string characterId)
    {
        if (string.IsNullOrWhiteSpace(userCharactersDirectory) || string.IsNullOrWhiteSpace(characterId))
        {
            return false;
        }

        string fullRoot = Path.GetFullPath(userCharactersDirectory);
        if (!CharacterPackValidator.TryResolveConfinedPath(fullRoot, characterId, out string targetDir))
        {
            return false;
        }

        if (!Directory.Exists(targetDir))
        {
            return false;
        }

        Directory.Delete(targetDir, recursive: true);
        return true;
    }

    /// <summary>
    /// Exports a validated character pack (`character.json`, `preview.png`, and referenced sheets) into a `.zip` bundle.
    /// </summary>
    public static void ExportPackToZip(CharacterPackDescriptor pack, string destinationZipPath)
    {
        ArgumentNullException.ThrowIfNull(pack);
        if (string.IsNullOrWhiteSpace(destinationZipPath))
        {
            throw new ArgumentException("Destination zip path is required.", nameof(destinationZipPath));
        }

        string fullPackRoot = Path.GetFullPath(pack.RootDirectory);
        string fullDest = Path.GetFullPath(destinationZipPath);
        string? destParent = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrWhiteSpace(destParent))
        {
            Directory.CreateDirectory(destParent);
        }

        string tempZip = fullDest + ".tmp";
        if (File.Exists(tempZip))
        {
            File.Delete(tempZip);
        }

        try
        {
            using (FileStream fs = new(tempZip, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (ZipArchive archive = new(fs, ZipArchiveMode.Create))
            {
                string manifestPath = Path.Combine(fullPackRoot, "character.json");
                if (File.Exists(manifestPath))
                {
                    archive.CreateEntryFromFile(manifestPath, "character.json", CompressionLevel.Optimal);
                }

                HashSet<string> addedRelPaths = new(StringComparer.OrdinalIgnoreCase) { "character.json" };

                if (!string.IsNullOrWhiteSpace(pack.Manifest.Preview) &&
                    CharacterPackValidator.TryResolveConfinedPath(fullPackRoot, pack.Manifest.Preview, out string previewFull) &&
                    File.Exists(previewFull))
                {
                    string entryName = pack.Manifest.Preview.Replace('\\', '/').TrimStart('/');
                    if (addedRelPaths.Add(entryName))
                    {
                        archive.CreateEntryFromFile(previewFull, entryName, CompressionLevel.Optimal);
                    }
                }

                foreach (AnimationClipDefinition clip in pack.Manifest.Animations.Values)
                {
                    if (CharacterPackValidator.TryResolveConfinedPath(fullPackRoot, clip.Sheet, out string sheetFull) &&
                        File.Exists(sheetFull))
                    {
                        string entryName = clip.Sheet.Replace('\\', '/').TrimStart('/');
                        if (addedRelPaths.Add(entryName))
                        {
                            archive.CreateEntryFromFile(sheetFull, entryName, CompressionLevel.Optimal);
                        }
                    }
                }
            }

            File.Move(tempZip, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempZip))
            {
                File.Delete(tempZip);
            }
            throw;
        }
    }

    /// <summary>
    /// Safely extracts, validates, and imports a `.zip` character pack into <paramref name="userCharactersDirectory"/>.
    /// Enforces Zip-Slip confinement and archive size bounds before persisting.
    /// </summary>
    public static ValidationResult ImportPackFromZip(
        string userCharactersDirectory,
        string zipFilePath,
        bool overwriteExisting = false)
    {
        const int maxArchiveEntries = 64;
        const long maxTotalUncompressedBytes = 32L * 1024 * 1024;

        if (string.IsNullOrWhiteSpace(userCharactersDirectory))
        {
            throw new ArgumentException("User characters directory is required.", nameof(userCharactersDirectory));
        }

        if (string.IsNullOrWhiteSpace(zipFilePath) || !File.Exists(zipFilePath))
        {
            return new ValidationResult(false, ["Zip archive was not found."], null);
        }

        string tempStage = Path.Combine(Path.GetTempPath(), "DeskMateZipImport_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempStage);

        try
        {
            string fullStageRoot = Path.GetFullPath(tempStage);
            using (ZipArchive archive = ZipFile.OpenRead(zipFilePath))
            {
                if (archive.Entries.Count == 0 || archive.Entries.Count > maxArchiveEntries)
                {
                    return new ValidationResult(false, [$"Zip archive must contain between 1 and {maxArchiveEntries} entries."], null);
                }

                long totalUncompressed = 0;
                long totalCopiedBytes = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue; // Directory entry.
                    }

                    totalUncompressed += entry.Length;
                    if (totalUncompressed > maxTotalUncompressedBytes || entry.Length > maxTotalUncompressedBytes)
                    {
                        return new ValidationResult(false, ["Zip archive exceeds the 32 MB uncompressed safety limit."], null);
                    }

                    string normalizedRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                    if (!CharacterPackValidator.TryResolveConfinedPath(fullStageRoot, normalizedRel, out string destPath))
                    {
                        return new ValidationResult(false, [$"Rejected unsafe archive entry path '{entry.FullName}'."], null);
                    }

                    string? parentDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrWhiteSpace(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    using Stream entryStream = entry.Open();
                    using FileStream outFs = new(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    totalCopiedBytes += CopyWithByteCap(entryStream, outFs, maxTotalUncompressedBytes - totalCopiedBytes);
                }
            }

            string? packRoot = ResolveExtractedPackRoot(fullStageRoot);
            if (packRoot is null)
            {
                return new ValidationResult(false, ["No valid 'character.json' was found inside the zip archive."], null);
            }

            string manifestPath = Path.Combine(packRoot, "character.json");
            JsonSerializerOptions readOpts = new()
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };

            CharacterManifest? manifest = JsonSerializer.Deserialize<CharacterManifest>(File.ReadAllText(manifestPath, Encoding.UTF8), readOpts);
            if (manifest is null)
            {
                return new ValidationResult(false, ["'character.json' inside the archive could not be parsed."], null);
            }

            manifest.Id = SanitizeCharacterId(string.IsNullOrWhiteSpace(manifest.Id) ? manifest.Name : manifest.Id);
            ValidationResult preCheck = CharacterPackValidator.Validate(manifest, packRoot, SpriteFrameCache.ProbeImageDimensions);
            if (!preCheck.IsValid)
            {
                return preCheck;
            }

            string fullUserRoot = Path.GetFullPath(userCharactersDirectory);
            Directory.CreateDirectory(fullUserRoot);

            string targetId = manifest.Id;
            if (!overwriteExisting)
            {
                int suffix = 2;
                while (Directory.Exists(Path.Combine(fullUserRoot, targetId)))
                {
                    string suffixStr = $"-{suffix++}";
                    string basePrefix = manifest.Id.Length + suffixStr.Length > 48
                        ? manifest.Id[..(48 - suffixStr.Length)].TrimEnd('-', '_')
                        : manifest.Id;
                    targetId = SanitizeCharacterId(basePrefix + suffixStr);
                }
            }

            manifest.Id = targetId;
            if (!CharacterPackValidator.TryResolveConfinedPath(fullUserRoot, targetId, out string finalPackDir))
            {
                return new ValidationResult(false, [$"Resolved target path for '{targetId}' escapes user characters directory."], null);
            }

            if (Directory.Exists(finalPackDir))
            {
                Directory.Delete(finalPackDir, recursive: true);
            }
            Directory.CreateDirectory(finalPackDir);

            HashSet<string> filesToCopy = new(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(manifest.Preview))
            {
                filesToCopy.Add(manifest.Preview);
            }
            foreach (AnimationClipDefinition clip in manifest.Animations.Values)
            {
                filesToCopy.Add(clip.Sheet);
            }

            foreach (string relAsset in filesToCopy)
            {
                if (CharacterPackValidator.TryResolveConfinedPath(packRoot, relAsset, out string srcAsset) &&
                    File.Exists(srcAsset) &&
                    CharacterPackValidator.TryResolveConfinedPath(finalPackDir, relAsset, out string dstAsset))
                {
                    string? dstParent = Path.GetDirectoryName(dstAsset);
                    if (!string.IsNullOrWhiteSpace(dstParent))
                    {
                        Directory.CreateDirectory(dstParent);
                    }
                    File.Copy(srcAsset, dstAsset, overwrite: true);
                }
            }

            string updatedJson = JsonSerializer.Serialize(manifest, JsonOptions);
            File.WriteAllText(Path.Combine(finalPackDir, "character.json"), updatedJson + Environment.NewLine, Encoding.UTF8);

            return CharacterPackValidator.Validate(manifest, finalPackDir, SpriteFrameCache.ProbeImageDimensions);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            return new ValidationResult(false, [$"Failed to read character archive: {ex.Message}"], null);
        }
        finally
        {
            if (Directory.Exists(tempStage))
            {
                Directory.Delete(tempStage, recursive: true);
            }
        }
    }

    private static string? ResolveExtractedPackRoot(string stageRoot)
    {
        if (File.Exists(Path.Combine(stageRoot, "character.json")))
        {
            return stageRoot;
        }

        string[] subDirs = Directory.GetDirectories(stageRoot);
        if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], "character.json")))
        {
            return subDirs[0];
        }

        return null;
    }

    private static long CopyWithByteCap(Stream source, Stream destination, long maxBytes)
    {
        byte[] buffer = new byte[16384];
        long written = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            written += read;
            if (written > maxBytes)
            {
                throw new InvalidDataException("Archive exceeds safety size limit.");
            }
            destination.Write(buffer, 0, read);
        }

        return written;
    }

    private static Dictionary<string, CharacterDialogueSet> BuildCleanedDialogues(Dictionary<string, CharacterDialogueSet> input)
    {
        Dictionary<string, CharacterDialogueSet> result = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string lang, CharacterDialogueSet src) in input)
        {
            CharacterDialogueSet cleaned = new()
            {
                Greet = CleanLines(src.Greet),
                Click = CleanLines(src.Click),
                Pet = CleanLines(src.Pet),
                Drag = CleanLines(src.Drag),
                Idle = CleanLines(src.Idle),
                BreakReminder = CleanLines(src.BreakReminder)
            };

            if (cleaned.Greet.Count > 0 || cleaned.Click.Count > 0 || cleaned.Pet.Count > 0 ||
                cleaned.Drag.Count > 0 || cleaned.Idle.Count > 0 || cleaned.BreakReminder.Count > 0)
            {
                result[lang.ToLowerInvariant()] = cleaned;
            }
        }

        return result;
    }

    private static List<string> CleanLines(IReadOnlyList<string> lines) =>
        lines
            .Select(static l => l?.Trim() ?? string.Empty)
            .Where(static l => l.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static int GetClipSortOrder(string key) => key.ToLowerInvariant() switch
    {
        "idle" => 0,
        "walk" => 1,
        "walkleft" => 2,
        "sit" => 3,
        "sleep" => 4,
        "happy" => 5,
        "surprised" => 6,
        "drag" => 7,
        "fall" => 8,
        "action" => 9,
        "wave" => 10,
        "climb" => 11,
        "climbleft" => 12,
        _ => 100
    };
}
