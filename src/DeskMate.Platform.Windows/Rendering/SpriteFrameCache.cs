using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using DeskMate.Core.Models;
using DeskMate.Core.Validation;

namespace DeskMate.Platform.Windows.Rendering;

/// <summary>
/// Pre-scaled 32bpp premultiplied BGRA sprite frames ready for zero-allocation blit into a Win32 DIBSection.
/// </summary>
public sealed class SpriteFrameCache : IDisposable
{
    private readonly Dictionary<FrameCacheKey, byte[]> _frames = [];
    private bool _disposed;

    /// <summary>Target physical pixel width of every scaled frame.</summary>
    public int ScaledWidth { get; private set; } = 1;

    /// <summary>Target physical pixel height of every scaled frame.</summary>
    public int ScaledHeight { get; private set; } = 1;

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
    /// Decodes and pre-scales all clips of <paramref name="pack"/> for the current scale and DPI.
    /// </summary>
    public void Rebuild(CharacterPackDescriptor pack, double userScale, double dpiScale)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(pack);

        _frames.Clear();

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

                    byte[] pbgra = ExtractScaledPremultipliedFrame(
                        sheetBitmap,
                        srcX,
                        srcY,
                        manifest.FrameWidth,
                        manifest.FrameHeight,
                        targetW,
                        targetH,
                        interp,
                        pixelOffset);

                    _frames[key] = pbgra;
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

    /// <summary>Gets the pre-scaled PBGRA buffer for the specified sheet coordinate.</summary>
    public bool TryGetFrame(string sheetRelativePath, int row, int column, out byte[] pbgraBuffer) =>
        _frames.TryGetValue(new FrameCacheKey(sheetRelativePath, row, column), out pbgraBuffer!);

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

    private static unsafe byte[] ExtractScaledPremultipliedFrame(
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

        byte[] output = new byte[dstW * dstH * 4];
        BitmapData data = scaled.LockBits(
            new Rectangle(0, 0, dstW, dstH),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppPArgb);
        try
        {
            int rowBytes = dstW * 4;
            for (int y = 0; y < dstH; y++)
            {
                byte* srcRow = (byte*)data.Scan0 + (y * data.Stride);
                fixed (byte* dstPtr = &output[y * rowBytes])
                {
                    Buffer.MemoryCopy(srcRow, dstPtr, rowBytes, rowBytes);
                }
            }
        }
        finally
        {
            scaled.UnlockBits(data);
        }

        return output;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _frames.Clear();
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
