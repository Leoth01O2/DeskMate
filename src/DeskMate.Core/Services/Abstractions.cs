using DeskMate.Core.Models;

namespace DeskMate.Core.Services;

/// <summary>
/// Time provider abstraction enabling deterministic simulation and unit testing.
/// </summary>
public interface IClock
{
    /// <summary>Current local time.</summary>
    DateTimeOffset LocalNow { get; }
}

/// <summary>
/// Default wall-clock implementation.
/// </summary>
public sealed class SystemClock : IClock
{
    /// <inheritdoc />
    public DateTimeOffset LocalNow => DateTimeOffset.Now;
}

/// <summary>
/// Random source abstraction for deterministic tests.
/// </summary>
public interface IRandomSource
{
    /// <summary>Returns a random floating-point value in [0.0, 1.0).</summary>
    double NextDouble();

    /// <summary>Returns a random integer in [minInclusive, maxExclusive).</summary>
    int NextInt(int minInclusive, int maxExclusive);
}

/// <summary>
/// Default thread-safe random implementation backed by <see cref="Random.Shared"/>.
/// </summary>
public sealed class SystemRandomSource : IRandomSource
{
    /// <inheritdoc />
    public double NextDouble() => Random.Shared.NextDouble();

    /// <inheritdoc />
    public int NextInt(int minInclusive, int maxExclusive) => Random.Shared.Next(minInclusive, maxExclusive);
}

/// <summary>
/// Reads and persists user application settings.
/// </summary>
public interface ISettingsStore
{
    /// <summary>Loads settings, falling back to normalized defaults on error.</summary>
    AppSettings Load();

    /// <summary>Persists settings safely and atomically.</summary>
    void Save(AppSettings settings);
}

/// <summary>
/// Discovers and validates available character packs on disk.
/// </summary>
public interface ICharacterRepository
{
    /// <summary>Root directory containing character subfolders.</summary>
    string CharactersDirectory { get; }

    /// <summary>Loads all valid character packs.</summary>
    IReadOnlyList<CharacterPackDescriptor> LoadAll(out IReadOnlyList<string> warnings);
}

/// <summary>
/// Queries OS display geometry and fullscreen occlusion state.
/// </summary>
public interface IScreenService
{
    /// <summary>Gets all currently connected displays.</summary>
    IReadOnlyList<MonitorDescriptor> GetMonitors();

    /// <summary>Gets the monitor containing the specified point, or the primary monitor.</summary>
    MonitorDescriptor GetMonitorAt(int physicalX, int physicalY);

    /// <summary>Checks whether an active fullscreen non-shell window covers the specified monitor.</summary>
    bool IsMonitorCoveredByFullscreenApp(MonitorDescriptor monitor);

    /// <summary>Returns visible top-level non-maximized window bounds on the given monitor in Z-order (top to bottom).</summary>
    IReadOnlyList<ScreenRect> GetVisibleWindowPlatforms(MonitorDescriptor monitor);

    /// <summary>Returns visible top-level non-maximized window handles and bounds on the given monitor.</summary>
    IReadOnlyList<WindowPlatformInfo> GetVisibleWindowPlatformInfos(MonitorDescriptor monitor) =>
        GetVisibleWindowPlatforms(monitor).Select(r => new WindowPlatformInfo(nint.Zero, r)).ToList();

    /// <summary>Reads live physical bounds of a previously attached window handle, or false if closed/minimized/maximized.</summary>
    bool TryGetWindowBounds(nint windowHandle, out ScreenRect bounds)
    {
        bounds = default;
        return false;
    }
}
