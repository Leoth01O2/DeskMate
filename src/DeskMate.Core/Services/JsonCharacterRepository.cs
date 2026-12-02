using System.Text.Json;
using DeskMate.Core.Models;
using DeskMate.Core.Validation;

namespace DeskMate.Core.Services;

/// <summary>
/// Discovers and validates character packs stored as subdirectories under a root characters folder.
/// </summary>
public sealed class JsonCharacterRepository : ICharacterRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly Func<string, (int Width, int Height)?>? _imageDimensionsProbe;

    /// <inheritdoc />
    public string CharactersDirectory { get; }

    /// <summary>Initializes the repository pointing at <paramref name="charactersDirectory"/>.</summary>
    public JsonCharacterRepository(
        string charactersDirectory,
        Func<string, (int Width, int Height)?>? imageDimensionsProbe = null)
    {
        if (string.IsNullOrWhiteSpace(charactersDirectory))
        {
            throw new ArgumentException("Characters directory is required.", nameof(charactersDirectory));
        }

        CharactersDirectory = Path.GetFullPath(charactersDirectory);
        _imageDimensionsProbe = imageDimensionsProbe;
    }

    /// <inheritdoc />
    public IReadOnlyList<CharacterPackDescriptor> LoadAll(out IReadOnlyList<string> warnings)
    {
        List<CharacterPackDescriptor> packs = [];
        List<string> warnList = [];

        if (!Directory.Exists(CharactersDirectory))
        {
            warnList.Add($"Characters directory does not exist: {CharactersDirectory}");
            warnings = warnList;
            return packs;
        }

        foreach (string dir in Directory.EnumerateDirectories(CharactersDirectory).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            string manifestPath = Path.Combine(dir, "character.json");
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            try
            {
                string json = File.ReadAllText(manifestPath);
                CharacterManifest? manifest = JsonSerializer.Deserialize<CharacterManifest>(json, JsonOptions);
                ValidationResult validation = CharacterPackValidator.Validate(manifest, dir, _imageDimensionsProbe);
                if (validation.IsValid && validation.Descriptor is not null)
                {
                    packs.Add(validation.Descriptor);
                }
                else
                {
                    warnList.Add($"Skipped '{Path.GetFileName(dir)}': {string.Join("; ", validation.Errors)}");
                }
            }
            catch (Exception ex)
            {
                warnList.Add($"Failed reading '{Path.GetFileName(dir)}': {ex.Message}");
            }
        }

        warnings = warnList;
        return packs;
    }
}
