using System.Text.Json;
using DeskMate.Core.Models;

namespace DeskMate.Core.Services;

/// <summary>
/// Atomically persists <see cref="AppSettings"/> as JSON with corruption backup and recovery.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsFilePath;

    /// <summary>Initializes a store backed by <paramref name="settingsFilePath"/>.</summary>
    public JsonSettingsStore(string settingsFilePath)
    {
        if (string.IsNullOrWhiteSpace(settingsFilePath))
        {
            throw new ArgumentException("Settings file path is required.", nameof(settingsFilePath));
        }

        _settingsFilePath = Path.GetFullPath(settingsFilePath);
    }

    /// <inheritdoc />
    public AppSettings Load()
    {
        if (!File.Exists(_settingsFilePath))
        {
            AppSettings defaults = new();
            defaults.Normalize();
            return defaults;
        }

        try
        {
            string json = File.ReadAllText(_settingsFilePath);
            AppSettings loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            loaded.Normalize();
            return loaded;
        }
        catch
        {
            try
            {
                string corruptPath = _settingsFilePath + ".corrupt." + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss");
                File.Copy(_settingsFilePath, corruptPath, overwrite: true);
            }
            catch
            {
                // Best-effort backup only.
            }

            AppSettings fallback = new();
            fallback.Normalize();
            return fallback;
        }
    }

    /// <inheritdoc />
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        AppSettings copy = settings.Clone();
        copy.Normalize();

        string? directory = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = _settingsFilePath + ".tmp";
        string json = JsonSerializer.Serialize(copy, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsFilePath, overwrite: true);
    }
}
