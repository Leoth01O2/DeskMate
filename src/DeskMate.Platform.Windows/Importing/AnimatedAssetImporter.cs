using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using DeskMate.Core.Models;
using DeskMate.Core.Validation;

namespace DeskMate.Platform.Windows.Importing;

/// <summary>
/// Normalized sprite clip ready for atlas serialization and in-editor playback preview.
/// Owns all normalized 256x256 ARGB bitmaps and disposes them cleanly on release.
/// </summary>
public sealed class ImportedAnimationClip : IDisposable
{
    private readonly List<Bitmap> _frames;
    private bool _disposed;

    /// <summary>Target cell width in pixels.</summary>
    public const int CellSize = 256;

    /// <summary>Baseline vertical pixel coordinate matching standard DeskMate floor anchor.</summary>
    public const int FloorPixelY = 238;

    /// <summary>Maximum number of frames stored per clip row to stay safely within 8192px sheet limits.</summary>
    public const int MaxFramesPerClip = CharacterPackValidator.MaxSheetDimension / CellSize;

    /// <summary>Normalized 256x256 ARGB frame sequence.</summary>
    public IReadOnlyList<Bitmap> Frames => _frames;

    /// <summary>Optional per-frame display durations in milliseconds (GIF imports).</summary>
    public List<int>? FrameDurationsMs { get; set; }

    /// <summary>Uniform playback speed in frames per second when <see cref="FrameDurationsMs"/> is null.</summary>
    public double Fps { get; set; } = 12.0;

    /// <summary>Whether playback loops continuously.</summary>
    public bool Loop { get; set; } = true;

    /// <summary>Whether horizontal mirroring is allowed when facing left.</summary>
    public bool AllowFlipX { get; set; } = true;

    /// <summary>Human-readable summary label (source filename or frame count).</summary>
    public string SourceSummary { get; set; } = string.Empty;

    /// <summary>Initializes an <see cref="ImportedAnimationClip"/> taking ownership of <paramref name="frames"/>.</summary>
    public ImportedAnimationClip(IEnumerable<Bitmap> frames)
    {
        _frames = frames.ToList();
        if (_frames.Count == 0)
        {
            throw new ArgumentException("At least one frame is required.", nameof(frames));
        }
    }

    /// <summary>Computes total cycle duration in seconds.</summary>
    public double TotalDurationSeconds
    {
        get
        {
            if (FrameDurationsMs is { Count: > 0 } durations && durations.Count == _frames.Count)
            {
                return Math.Max(0.1, durations.Sum(ms => Math.Clamp(ms, 10, 10000)) / 1000.0);
            }

            return Math.Max(0.1, _frames.Count / Math.Clamp(Fps, 0.5, 60.0));
        }
    }

    /// <summary>Clones frame bitmaps and timing metadata for independent editing or snapshot persistence.</summary>
    public ImportedAnimationClip Clone()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        List<Bitmap> copies = new(_frames.Count);
        foreach (Bitmap bmp in _frames)
        {
            copies.Add(new Bitmap(bmp));
        }

        return new ImportedAnimationClip(copies)
        {
            FrameDurationsMs = FrameDurationsMs is null ? null : [.. FrameDurationsMs],
            Fps = Fps,
            Loop = Loop,
            AllowFlipX = AllowFlipX,
            SourceSummary = SourceSummary
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (Bitmap bmp in _frames)
        {
            bmp.Dispose();
        }
        _frames.Clear();
    }
}

/// <summary>
/// Decodes Animated GIFs, multi-file image sequences, sprite sheets, and static images
/// into normalized 256x256 ARGB clips aligned cleanly to DeskMate's floor anchor.
/// </summary>
public static class AnimatedAssetImporter
{
    private const int PropertyTagFrameDelay = 0x5100;

    /// <summary>
    /// Suggests initial grid dimensions when importing a single multi-frame sprite sheet image.
    /// Returns (1, 1) if no clean horizontal strip pattern is detected.
    /// </summary>
    public static (int Columns, int Rows) SuggestSpriteGrid(string filePath)
    {
        try
        {
            using FileStream fs = File.OpenRead(filePath);
            using Image img = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false);
            if (img.Width <= 0 || img.Height <= 0)
            {
                return (1, 1);
            }

            // Skip animated GIFs since they already carry frame dimension metadata.
            if (img.FrameDimensionsList.Any(g => g == FrameDimension.Time.Guid) &&
                img.GetFrameCount(FrameDimension.Time) > 1)
            {
                return (1, 1);
            }

            if (img.Width >= img.Height * 2 && img.Width % img.Height == 0)
            {
                int cols = Math.Clamp(img.Width / img.Height, 1, 64);
                return (cols, 1);
            }

            return (1, 1);
        }
        catch
        {
            return (1, 1);
        }
    }

    /// <summary>
    /// Imports a single Animated GIF, sprite sheet, or static image into normalized 256x256 frames.
    /// </summary>
    public static ImportedAnimationClip ImportFromFile(
        string filePath,
        RenderHint renderHint,
        int columns = 1,
        int rows = 1,
        double defaultFps = 12.0,
        bool loop = true,
        bool allowFlipX = true)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Animation source file was not found.", filePath);
        }

        byte[] rawBytes = File.ReadAllBytes(filePath);
        using MemoryStream ms = new(rawBytes);
        using Image img = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: true);

        bool isAnimatedGif = img.FrameDimensionsList.Contains(FrameDimension.Time.Guid) &&
                             img.GetFrameCount(FrameDimension.Time) > 1;

        if (isAnimatedGif)
        {
            return ImportAnimatedGif(img, Path.GetFileName(filePath), renderHint, loop, allowFlipX);
        }

        if (columns > 1 || rows > 1)
        {
            return ImportSpriteGrid(img, Path.GetFileName(filePath), renderHint, Math.Max(1, columns), Math.Max(1, rows), defaultFps, loop, allowFlipX);
        }

        using Bitmap single = new(img);
        List<Bitmap> normalized = NormalizeBitmaps([single], renderHint);
        return new ImportedAnimationClip(normalized)
        {
            Fps = Math.Clamp(defaultFps, 0.5, 60.0),
            Loop = loop,
            AllowFlipX = allowFlipX,
            SourceSummary = Path.GetFileName(filePath)
        };
    }

    /// <summary>
    /// Imports a multi-file frame sequence (e.g. exported PNG frames), naturally ordered by filename.
    /// </summary>
    public static ImportedAnimationClip ImportFromImageSequence(
        IReadOnlyList<string> filePaths,
        RenderHint renderHint,
        double fps = 12.0,
        bool loop = true,
        bool allowFlipX = true)
    {
        if (filePaths is null || filePaths.Count == 0)
        {
            throw new ArgumentException("At least one image file is required.", nameof(filePaths));
        }

        List<string> ordered = filePaths
            .Where(File.Exists)
            .OrderBy(Path.GetFileName, NaturalSortComparer.Instance)
            .ToList();

        if (ordered.Count == 0)
        {
            throw new FileNotFoundException("No readable frame files were found.");
        }

        // Uniformly sample if sequence exceeds 32 frames so every clip stays cleanly in one atlas row.
        List<int> selectedIndices = BuildUniformSampleIndices(ordered.Count, ImportedAnimationClip.MaxFramesPerClip);
        List<Bitmap> rawFrames = new(selectedIndices.Count);
        try
        {
            foreach (int idx in selectedIndices)
            {
                using FileStream fs = File.OpenRead(ordered[idx]);
                using Image loaded = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: true);
                rawFrames.Add(new Bitmap(loaded));
            }

            List<Bitmap> normalized = NormalizeBitmaps(rawFrames, renderHint);
            double effectiveFps = selectedIndices.Count == ordered.Count
                ? Math.Clamp(fps, 0.5, 60.0)
                : Math.Clamp(fps * (selectedIndices.Count / (double)ordered.Count), 0.5, 60.0);

            string summary = ordered.Count == 1
                ? Path.GetFileName(ordered[0])
                : $"{ordered.Count} frames ({Path.GetFileName(ordered[0])}..)";

            return new ImportedAnimationClip(normalized)
            {
                Fps = effectiveFps,
                Loop = loop,
                AllowFlipX = allowFlipX,
                SourceSummary = summary
            };
        }
        finally
        {
            foreach (Bitmap bmp in rawFrames)
            {
                bmp.Dispose();
            }
        }
    }

    /// <summary>
    /// Extracts an existing clip directly from an installed character pack's sprite sheet so unmodified slots stay intact.
    /// </summary>
    public static ImportedAnimationClip? TryExtractFromPack(CharacterPackDescriptor pack, string clipKey)
    {
        if (!pack.Manifest.Animations.TryGetValue(clipKey, out AnimationClipDefinition? clip))
        {
            return null;
        }

        if (!CharacterPackValidator.TryResolveConfinedPath(pack.RootDirectory, clip.Sheet, out string sheetPath) ||
            !File.Exists(sheetPath))
        {
            return null;
        }

        using FileStream fs = File.OpenRead(sheetPath);
        using Image rawSheet = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: true);
        using Bitmap sheetBitmap = new(rawSheet);

        int count = Math.Clamp(clip.Frames, 1, ImportedAnimationClip.MaxFramesPerClip);
        List<Bitmap> extracted = new(count);
        bool directCopySize = pack.Manifest.FrameWidth == ImportedAnimationClip.CellSize &&
                              pack.Manifest.FrameHeight == ImportedAnimationClip.CellSize;

        List<Bitmap> tempToNormalize = [];
        try
        {
            for (int f = 0; f < count; f++)
            {
                int srcX = (clip.ColStart + f) * pack.Manifest.FrameWidth;
                int srcY = clip.Row * pack.Manifest.FrameHeight;
                if (srcX + pack.Manifest.FrameWidth > sheetBitmap.Width ||
                    srcY + pack.Manifest.FrameHeight > sheetBitmap.Height)
                {
                    break;
                }

                Rectangle srcRect = new(srcX, srcY, pack.Manifest.FrameWidth, pack.Manifest.FrameHeight);
                if (directCopySize)
                {
                    Bitmap cell = new(ImportedAnimationClip.CellSize, ImportedAnimationClip.CellSize, PixelFormat.Format32bppArgb);
                    using Graphics g = Graphics.FromImage(cell);
                    g.Clear(Color.Transparent);
                    g.DrawImage(sheetBitmap, new Rectangle(0, 0, cell.Width, cell.Height), srcRect, GraphicsUnit.Pixel);
                    extracted.Add(cell);
                }
                else
                {
                    Bitmap slice = new(pack.Manifest.FrameWidth, pack.Manifest.FrameHeight, PixelFormat.Format32bppArgb);
                    using Graphics g = Graphics.FromImage(slice);
                    g.Clear(Color.Transparent);
                    g.DrawImage(sheetBitmap, new Rectangle(0, 0, slice.Width, slice.Height), srcRect, GraphicsUnit.Pixel);
                    tempToNormalize.Add(slice);
                }
            }

            if (!directCopySize && tempToNormalize.Count > 0)
            {
                extracted = NormalizeBitmaps(tempToNormalize, pack.Manifest.RenderHint);
            }

            if (extracted.Count == 0)
            {
                return null;
            }

            return new ImportedAnimationClip(extracted)
            {
                Fps = Math.Clamp(clip.Fps, 0.5, 60.0),
                Loop = clip.Loop,
                AllowFlipX = clip.AllowFlipX,
                FrameDurationsMs = clip.FrameDurationsMs is { Count: > 0 } d && d.Count == extracted.Count
                    ? [.. d]
                    : null,
                SourceSummary = $"{clipKey} ({extracted.Count}f)"
            };
        }
        catch
        {
            foreach (Bitmap bmp in extracted)
            {
                bmp.Dispose();
            }
            throw;
        }
        finally
        {
            foreach (Bitmap bmp in tempToNormalize)
            {
                bmp.Dispose();
            }
        }
    }

    /// <summary>
    /// Normalizes a sequence of arbitrary-sized frames into uniform 256x256 ARGB cells
    /// anchored consistently to the character floor without frame-to-frame jitter.
    /// </summary>
    public static List<Bitmap> NormalizeBitmaps(IReadOnlyList<Bitmap> rawFrames, RenderHint renderHint)
    {
        if (rawFrames.Count == 0)
        {
            throw new ArgumentException("At least one bitmap is required.", nameof(rawFrames));
        }

        // Preserve exact pixel placement if frames are already native 256x256 DeskMate cells.
        if (rawFrames.All(b => b.Width == ImportedAnimationClip.CellSize && b.Height == ImportedAnimationClip.CellSize))
        {
            List<Bitmap> direct = new(rawFrames.Count);
            foreach (Bitmap src in rawFrames)
            {
                Bitmap copy = new(ImportedAnimationClip.CellSize, ImportedAnimationClip.CellSize, PixelFormat.Format32bppArgb);
                using Graphics g = Graphics.FromImage(copy);
                g.Clear(Color.Transparent);
                g.DrawImage(src, 0, 0, ImportedAnimationClip.CellSize, ImportedAnimationClip.CellSize);
                direct.Add(copy);
            }
            return direct;
        }

        int canvasW = rawFrames.Max(b => Math.Max(1, b.Width));
        int canvasH = rawFrames.Max(b => Math.Max(1, b.Height));
        Rectangle unionBounds = ComputeClipUnionOpaqueBounds(rawFrames, canvasW, canvasH);

        const int maxTargetW = 224;
        const int maxTargetH = 216;
        double scale = Math.Min(maxTargetW / (double)Math.Max(1, unionBounds.Width), maxTargetH / (double)Math.Max(1, unionBounds.Height));
        if (!double.IsFinite(scale) || scale <= 0)
        {
            scale = 1.0;
        }

        // Avoid tiny pixel art getting blurred away by gigantic upscale beyond 8x.
        if (renderHint == RenderHint.Pixel && scale >= 1.5)
        {
            scale = Math.Max(1.0, Math.Floor(scale));
        }

        double unionCenterX = unionBounds.Left + (unionBounds.Width * 0.5);
        double unionBottomY = unionBounds.Bottom;

        InterpolationMode interp = renderHint == RenderHint.Pixel
            ? InterpolationMode.NearestNeighbor
            : InterpolationMode.HighQualityBicubic;
        PixelOffsetMode offset = renderHint == RenderHint.Pixel
            ? PixelOffsetMode.Half
            : PixelOffsetMode.HighQuality;

        List<Bitmap> results = new(rawFrames.Count);
        foreach (Bitmap src in rawFrames)
        {
            Bitmap dst = new(ImportedAnimationClip.CellSize, ImportedAnimationClip.CellSize, PixelFormat.Format32bppArgb);
            using Graphics g = Graphics.FromImage(dst);
            g.Clear(Color.Transparent);
            g.InterpolationMode = interp;
            g.PixelOffsetMode = offset;
            g.SmoothingMode = renderHint == RenderHint.Pixel ? SmoothingMode.None : SmoothingMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            double drawX = (ImportedAnimationClip.CellSize * 0.5) - (unionCenterX * scale);
            double drawY = ImportedAnimationClip.FloorPixelY - (unionBottomY * scale);
            double drawW = src.Width * scale;
            double drawH = src.Height * scale;

            g.DrawImage(
                src,
                new RectangleF((float)drawX, (float)drawY, (float)drawW, (float)drawH),
                new RectangleF(0, 0, src.Width, src.Height),
                GraphicsUnit.Pixel);

            results.Add(dst);
        }

        return results;
    }

    private static ImportedAnimationClip ImportAnimatedGif(
        Image gif,
        string fileName,
        RenderHint renderHint,
        bool loop,
        bool allowFlipX)
    {
        FrameDimension dim = FrameDimension.Time;
        int totalFrames = gif.GetFrameCount(dim);
        List<int> rawDurationsMs = ExtractGifFrameDelaysMs(gif, totalFrames);

        List<int> sampledIndices = BuildUniformSampleIndices(totalFrames, ImportedAnimationClip.MaxFramesPerClip);
        List<int> sampledDurations = MergeSampledDurations(rawDurationsMs, sampledIndices);

        List<Bitmap> rawBitmaps = new(sampledIndices.Count);
        try
        {
            foreach (int frameIdx in sampledIndices)
            {
                gif.SelectActiveFrame(dim, frameIdx);
                Bitmap frameCopy = new(gif.Width, gif.Height, PixelFormat.Format32bppArgb);
                using Graphics g = Graphics.FromImage(frameCopy);
                g.Clear(Color.Transparent);
                g.DrawImage(gif, 0, 0, gif.Width, gif.Height);
                rawBitmaps.Add(frameCopy);
            }

            List<Bitmap> normalized = NormalizeBitmaps(rawBitmaps, renderHint);
            double totalSec = Math.Max(0.1, sampledDurations.Sum() / 1000.0);
            double avgFps = Math.Clamp(sampledDurations.Count / totalSec, 0.5, 60.0);

            string summary = sampledIndices.Count == totalFrames
                ? $"{fileName} ({totalFrames}f)"
                : $"{fileName} ({sampledIndices.Count}/{totalFrames}f)";

            return new ImportedAnimationClip(normalized)
            {
                FrameDurationsMs = sampledDurations,
                Fps = Math.Round(avgFps, 1),
                Loop = loop,
                AllowFlipX = allowFlipX,
                SourceSummary = summary
            };
        }
        finally
        {
            foreach (Bitmap bmp in rawBitmaps)
            {
                bmp.Dispose();
            }
        }
    }

    private static ImportedAnimationClip ImportSpriteGrid(
        Image sheetImg,
        string fileName,
        RenderHint renderHint,
        int columns,
        int rows,
        double fps,
        bool loop,
        bool allowFlipX)
    {
        int cellW = Math.Max(1, sheetImg.Width / columns);
        int cellH = Math.Max(1, sheetImg.Height / rows);

        using Bitmap sheetBmp = new(sheetImg);
        List<Bitmap> sliced = [];
        try
        {
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    Bitmap cell = new(cellW, cellH, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(cell))
                    {
                        g.Clear(Color.Transparent);
                        g.DrawImage(
                            sheetBmp,
                            new Rectangle(0, 0, cellW, cellH),
                            new Rectangle(c * cellW, r * cellH, cellW, cellH),
                            GraphicsUnit.Pixel);
                    }
                    sliced.Add(cell);
                }
            }

            // Trim trailing empty transparent grid slots (common in incomplete last sprite rows).
            while (sliced.Count > 1 && IsBitmapMostlyTransparent(sliced[^1]))
            {
                sliced[^1].Dispose();
                sliced.RemoveAt(sliced.Count - 1);
            }

            List<int> sampledIndices = BuildUniformSampleIndices(sliced.Count, ImportedAnimationClip.MaxFramesPerClip);
            List<Bitmap> kept = sampledIndices.Select(i => sliced[i]).ToList();
            List<Bitmap> normalized = NormalizeBitmaps(kept, renderHint);

            double effectiveFps = sampledIndices.Count == sliced.Count
                ? Math.Clamp(fps, 0.5, 60.0)
                : Math.Clamp(fps * (sampledIndices.Count / (double)sliced.Count), 0.5, 60.0);

            return new ImportedAnimationClip(normalized)
            {
                Fps = effectiveFps,
                Loop = loop,
                AllowFlipX = allowFlipX,
                SourceSummary = $"{fileName} ({normalized.Count}f)"
            };
        }
        finally
        {
            foreach (Bitmap bmp in sliced)
            {
                bmp.Dispose();
            }
        }
    }

    private static List<int> ExtractGifFrameDelaysMs(Image gif, int frameCount)
    {
        List<int> delays = new(frameCount);
        try
        {
            PropertyItem? prop = gif.GetPropertyItem(PropertyTagFrameDelay);
            if (prop?.Value is byte[] data)
            {
                for (int i = 0; i < frameCount; i++)
                {
                    int offset = i * 4;
                    int cs = offset + 4 <= data.Length ? BitConverter.ToInt32(data, offset) : 10;
                    int ms = cs * 10;
                    // Follow standard browser GIF rule: 0ms/10ms frames map to 100ms cadence.
                    delays.Add(ms < 20 ? 100 : Math.Clamp(ms, 20, 5000));
                }

                return delays;
            }
        }
        catch
        {
            // Fall through to uniform 100ms per frame.
        }

        for (int i = 0; i < frameCount; i++)
        {
            delays.Add(100);
        }

        return delays;
    }

    private static List<int> BuildUniformSampleIndices(int rawCount, int maxAllowed)
    {
        if (rawCount <= maxAllowed)
        {
            return Enumerable.Range(0, rawCount).ToList();
        }

        List<int> indices = new(maxAllowed);
        for (int i = 0; i < maxAllowed; i++)
        {
            int mapped = (int)Math.Floor(i * (rawCount / (double)maxAllowed));
            indices.Add(Math.Clamp(mapped, 0, rawCount - 1));
        }

        return indices;
    }

    private static List<int> MergeSampledDurations(IReadOnlyList<int> rawDurationsMs, IReadOnlyList<int> sampledIndices)
    {
        if (sampledIndices.Count == rawDurationsMs.Count)
        {
            return [.. rawDurationsMs];
        }

        List<int> merged = new(sampledIndices.Count);
        for (int i = 0; i < sampledIndices.Count; i++)
        {
            int start = sampledIndices[i];
            int end = i + 1 < sampledIndices.Count ? sampledIndices[i + 1] : rawDurationsMs.Count;
            int sum = 0;
            for (int k = start; k < end; k++)
            {
                sum += rawDurationsMs[k];
            }

            merged.Add(Math.Clamp(sum, 20, 10000));
        }

        return merged;
    }

    private static unsafe Rectangle ComputeClipUnionOpaqueBounds(IReadOnlyList<Bitmap> frames, int fallbackW, int fallbackH)
    {
        int minX = int.MaxValue;
        int minY = int.MaxValue;
        int maxX = -1;
        int maxY = -1;

        foreach (Bitmap raw in frames)
        {
            using Bitmap argb = raw.PixelFormat == PixelFormat.Format32bppArgb
                ? new Bitmap(raw)
                : raw.Clone(new Rectangle(0, 0, raw.Width, raw.Height), PixelFormat.Format32bppArgb);

            BitmapData? data = null;
            try
            {
                data = argb.LockBits(new Rectangle(0, 0, argb.Width, argb.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                byte* scan0 = (byte*)data.Scan0;
                for (int y = 0; y < argb.Height; y++)
                {
                    byte* row = scan0 + (y * data.Stride);
                    for (int x = 0; x < argb.Width; x++)
                    {
                        if (row[(x * 4) + 3] > 8)
                        {
                            if (x < minX) minX = x;
                            if (y < minY) minY = y;
                            if (x > maxX) maxX = x;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
            }
            finally
            {
                if (data is not null)
                {
                    argb.UnlockBits(data);
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            return new Rectangle(0, 0, Math.Max(1, fallbackW), Math.Max(1, fallbackH));
        }

        return Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
    }

    private static unsafe bool IsBitmapMostlyTransparent(Bitmap bmp)
    {
        using Bitmap argb = bmp.PixelFormat == PixelFormat.Format32bppArgb
            ? new Bitmap(bmp)
            : bmp.Clone(new Rectangle(0, 0, bmp.Width, bmp.Height), PixelFormat.Format32bppArgb);

        BitmapData? data = null;
        try
        {
            data = argb.LockBits(new Rectangle(0, 0, argb.Width, argb.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            byte* scan0 = (byte*)data.Scan0;
            for (int y = 0; y < argb.Height; y++)
            {
                byte* row = scan0 + (y * data.Stride);
                for (int x = 0; x < argb.Width; x++)
                {
                    if (row[(x * 4) + 3] > 12)
                    {
                        return false;
                    }
                }
            }

            return true;
        }
        finally
        {
            if (data is not null)
            {
                argb.UnlockBits(data);
            }
        }
    }

    private sealed class NaturalSortComparer : IComparer<string?>
    {
        public static readonly NaturalSortComparer Instance = new();

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string psz1, string psz2);

        public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? string.Empty, y ?? string.Empty);
    }
}
