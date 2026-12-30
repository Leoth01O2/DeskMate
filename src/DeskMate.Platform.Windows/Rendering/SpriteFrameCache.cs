using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using DeskMate.Core.Models;
using DeskMate.Core.Validation;

namespace DeskMate.Platform.Windows.Rendering;

/// <summary>
/// Tightly cropped 32bpp premultiplied BGRA sprite frame storing only the non-transparent bounding box.
/// </summary>
public readonly record struct TrimmedSpriteFrame(
    byte[] Pixels,
    int OffsetX,
    int OffsetY,
    int Width,
    int Height,
    int CanvasWidth,
    int CanvasHeight);

/// <summary>
/// Pre-scaled and tight-trimmed 32bpp premultiplied BGRA sprite frames ready for zero-allocation blit into a Win32 DIBSection.
/// Trimming fully transparent borders typically cuts resident frame-cache RAM by 50-75%.
/// </summary>
public sealed class SpriteFrameCache : IDisposable
{
    private readonly Dictionary<FrameCacheKey, TrimmedSpriteFrame> _frames = [];
    private bool _disposed;

    /// <summary>Target physical pixel width of the full frame canvas.</summary>
    public int ScaledWidth { get; private set; } = 1;

    /// <summary>Target physical pixel height of the full frame canvas.</summary>
    public int ScaledHeight { get; private set; } = 1;

    /// <summary>Total bytes held by trimmed frame pixel buffers in this cache.</summary>
    public long EstimatedMemoryBytes { get; private set; }

    /// <summary>Total bytes the same frames would have occupied without transparent-border trimming.</summary>
    public long UncompressedFullFrameBytes { get; private set; }

    /// <summary>Percentage of sprite RAM saved via transparent-border trimming [0..100].</summary>
    public double MemorySavedPercent => UncompressedFullFrameBytes > 0
        ? Math.Clamp((1.0 - ((double)EstimatedMemoryBytes / UncompressedFullFrameBytes)) * 100.0, 0.0, 100.0)
        : 0.0;

    /// <summary>Probes image dimensions safely without loading full bitmap data unnecessarily.</summary>
    public static (int Width, int Height)? ProbeImageDimensions(string fullPath)
    {
        try
        {
            if (!File.Exists(fullPath))
            {
                return null;
            }

            using FileStream stream = File.OpenRead(fullPath);
            using Image img = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
            return (img.Width, img.Height);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes, pre-scales, and tightly trims all clips of <paramref name="pack"/> for the current scale and DPI.
    /// </summary>
    public void Rebuild(CharacterPackDescriptor pack, double userScale, double dpiScale)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(pack);

        _frames.Clear();
        EstimatedMemoryBytes = 0;
        UncompressedFullFrameBytes = 0;

        CharacterManifest manifest = pack.Manifest;
        int targetW = Math.Max(16, (int)Math.Round(manifest.FrameWidth * userScale * dpiScale));
        int targetH = Math.Max(16, (int)Math.Round(manifest.FrameHeight * userScale * dpiScale));
        ScaledWidth = targetW;
        ScaledHeight = targetH;

        InterpolationMode interp = manifest.RenderHint == RenderHint.Pixel
            ? InterpolationMode.NearestNeighbor
            : InterpolationMode.HighQualityBicubic;

        PixelOffsetMode pixelOffset = manifest.RenderHint == RenderHint.Pixel
            ? PixelOffsetMode.Half
            : PixelOffsetMode.HighQuality;

        Dictionary<string, Bitmap> loadedSheets = new(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach ((string _, AnimationClipDefinition clip) in manifest.Animations)
            {
                if (!CharacterPackValidator.TryResolveConfinedPath(pack.RootDirectory, clip.Sheet, out string sheetPath))
                {
                    continue;
                }

                if (!loadedSheets.TryGetValue(sheetPath, out Bitmap? sheetBitmap))
                {
                    if (!File.Exists(sheetPath))
                    {
                        continue;
                    }

                    try
                    {
                        using FileStream fs = File.OpenRead(sheetPath);
                        using Image raw = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: true);
                        if (raw.Width > CharacterPackValidator.MaxSheetDimension || raw.Height > CharacterPackValidator.MaxSheetDimension)
                        {
                            continue;
                        }

                        sheetBitmap = new Bitmap(raw);
                        loadedSheets[sheetPath] = sheetBitmap;
                    }
                    catch
                    {
                        continue;
                    }
                }

                for (int f = 0; f < clip.Frames; f++)
                {
                    int col = clip.ColStart + f;
                    int row = clip.Row;
                    FrameCacheKey key = new(clip.Sheet, row, col);
                    if (_frames.ContainsKey(key))
                    {
                        continue;
                    }

                    int srcX = col * manifest.FrameWidth;
                    int srcY = row * manifest.FrameHeight;
                    if (srcX + manifest.FrameWidth > sheetBitmap.Width || srcY + manifest.FrameHeight > sheetBitmap.Height)
                    {
                        continue;
                    }

                    TrimmedSpriteFrame trimmed = ExtractScaledTrimmedFrame(
                        sheetBitmap,
                        srcX,
                        srcY,
                        manifest.FrameWidth,
                        manifest.FrameHeight,
                        targetW,
                        targetH,
                        interp,
                        pixelOffset);

                    _frames[key] = trimmed;
                    EstimatedMemoryBytes += trimmed.Pixels.Length;
                    UncompressedFullFrameBytes += (long)targetW * targetH * 4;
                }
            }
        }
        finally
        {
            foreach (Bitmap bmp in loadedSheets.Values)
            {
                bmp.Dispose();
            }
        }
    }

    /// <summary>Gets the pre-scaled tight-trimmed PBGRA frame for the specified sheet coordinate.</summary>
    public bool TryGetTrimmedFrame(string sheetRelativePath, int row, int column, out TrimmedSpriteFrame frame) =>
        _frames.TryGetValue(new FrameCacheKey(sheetRelativePath, row, column), out frame);

    /// <summary>Builds a small WPF/PNG preview bytes array for the first idle frame, if needed.</summary>
    public static byte[]? TryExtractPreviewPng(CharacterPackDescriptor pack)
    {
        if (!string.IsNullOrWhiteSpace(pack.PreviewFilePath) && File.Exists(pack.PreviewFilePath))
        {
            return File.ReadAllBytes(pack.PreviewFilePath);
        }

        if (!pack.Manifest.Animations.TryGetValue("idle", out AnimationClipDefinition? idle))
        {
            return null;
        }

        if (!CharacterPackValidator.TryResolveConfinedPath(pack.RootDirectory, idle.Sheet, out string sheetPath) || !File.Exists(sheetPath))
        {
            return null;
        }

        using Bitmap sheet = new(sheetPath);
        Rectangle src = new(
            idle.ColStart * pack.Manifest.FrameWidth,
            idle.Row * pack.Manifest.FrameHeight,
            pack.Manifest.FrameWidth,
            pack.Manifest.FrameHeight);

        if (src.Right > sheet.Width || src.Bottom > sheet.Height)
        {
            return null;
        }

        using Bitmap cell = new(pack.Manifest.FrameWidth, pack.Manifest.FrameHeight, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(cell))
        {
            g.Clear(Color.Transparent);
            g.DrawImage(sheet, new Rectangle(0, 0, cell.Width, cell.Height), src, GraphicsUnit.Pixel);
        }

        using MemoryStream ms = new();
        cell.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static unsafe TrimmedSpriteFrame ExtractScaledTrimmedFrame(
        Bitmap sourceSheet,
        int srcX,
        int srcY,
        int srcW,
        int srcH,
        int dstW,
        int dstH,
        InterpolationMode interp,
        PixelOffsetMode pixelOffset)
    {
        using Bitmap scaled = new(dstW, dstH, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(scaled))
        {
            g.Clear(Color.Transparent);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = interp;
            g.PixelOffsetMode = pixelOffset;
            g.SmoothingMode = SmoothingMode.HighQuality;

            g.DrawImage(
                sourceSheet,
                new Rectangle(0, 0, dstW, dstH),
                new Rectangle(srcX, srcY, srcW, srcH),
                GraphicsUnit.Pixel);
        }

        BitmapData data = scaled.LockBits(
            new Rectangle(0, 0, dstW, dstH),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppPArgb);
        try
        {
            int minX = dstW;
            int minY = dstH;
            int maxX = -1;
            int maxY = -1;

            for (int y = 0; y < dstH; y++)
            {
                uint* row = (uint*)((byte*)data.Scan0 + (y * data.Stride));
                for (int x = 0; x < dstW; x++)
                {
                    if ((row[x] >> 24) != 0u)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX < minX || maxY < minY)
            {
                return new TrimmedSpriteFrame([], 0, 0, 0, 0, dstW, dstH);
            }

            int cropW = maxX - minX + 1;
            int cropH = maxY - minY + 1;
            int cropRowBytes = cropW * 4;
            byte[] output = new byte[cropRowBytes * cropH];

            for (int y = 0; y < cropH; y++)
            {
                byte* srcRow = (byte*)data.Scan0 + ((minY + y) * data.Stride) + (minX * 4);
                fixed (byte* dstPtr = &output[y * cropRowBytes])
                {
                    Buffer.MemoryCopy(srcRow, dstPtr, cropRowBytes, cropRowBytes);
                }
            }

            return new TrimmedSpriteFrame(output, minX, minY, cropW, cropH, dstW, dstH);
        }
        finally
        {
            scaled.UnlockBits(data);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _frames.Clear();
        EstimatedMemoryBytes = 0;
        UncompressedFullFrameBytes = 0;
        _disposed = true;
    }

    private readonly record struct FrameCacheKey(string Sheet, int Row, int Column)
    {
        public bool Equals(FrameCacheKey other) =>
            Row == other.Row &&
            Column == other.Column &&
            string.Equals(Sheet, other.Sheet, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Sheet), Row, Column);
    }
}
