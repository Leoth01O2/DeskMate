using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using DeskMate.Core.Models;
using DeskMate.Core.Validation;
using DeskMate.Platform.Windows.Importing;
using DeskMate.Platform.Windows.Rendering;
using DeskMate.Platform.Windows.Services;

namespace DeskMate.Platform.Tests;

public sealed partial class AdversarialPlatformTests
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-_]{1,63}$", RegexOptions.Compiled)]
    private static partial Regex ValidIdRegex();

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    [InlineData("___")]
    [InlineData("!!!!!")]
    [InlineData("🔥🔥🔥")]
    [InlineData("a")]
    [InlineData("Đ")]
    [InlineData("_bad_start")]
    [InlineData("-dash-start-")]
    public void SanitizeCharacterId_PathologicalShortAndSymbolInputs_AlwaysMatchesSlugContract(string raw)
    {
        string slug = CustomCharacterPackWriter.SanitizeCharacterId(raw);
        Assert.Matches(ValidIdRegex(), slug);
        Assert.False(slug.EndsWith('-') || slug.EndsWith('_'), $"Slug '{slug}' should not end with separator.");
    }

    [Fact]
    public void SanitizeCharacterId_LongSeparatorRuns_NeverTruncatesToSingleCharacter()
    {
        string manyUnderscores = "x" + new string('_', 60) + "y";
        string alternatingSeparators = "a" + string.Concat(Enumerable.Repeat("-_", 30)) + "b";
        string longVietnamese = "  Đội___Hình---Siêu   Cấp   Vũ   Trụ   12345678901234567890  ";

        foreach (string input in new[] { manyUnderscores, alternatingSeparators, longVietnamese })
        {
            string slug = CustomCharacterPackWriter.SanitizeCharacterId(input);
            Assert.Matches(ValidIdRegex(), slug);
            Assert.True(slug.Length is >= 2 and <= 48, $"Unexpected slug length for '{input}': '{slug}'");
            Assert.False(slug.EndsWith('-') || slug.EndsWith('_'), $"Slug '{slug}' ended with separator.");
        }
    }

    [Fact]
    public void ImportPackFromZip_RejectsCorruptArchivesMalformedJsonAndInvalidContentGracefully()
    {
        string tempDir = CreateTempDir();
        string destDir = Path.Combine(tempDir, "dest");
        Directory.CreateDirectory(destDir);

        try
        {
            // 1. Corrupt/non-zip file bytes
            string fakeZip = Path.Combine(tempDir, "corrupt.zip");
            File.WriteAllBytes(fakeZip, "NOT A ZIP ARCHIVE AT ALL!!!"u8.ToArray());
            ValidationResult corruptRes = CustomCharacterPackWriter.ImportPackFromZip(destDir, fakeZip);
            Assert.False(corruptRes.IsValid);
            Assert.NotEmpty(corruptRes.Errors);

            // 2. Zip with malformed JSON inside character.json
            string badJsonZip = Path.Combine(tempDir, "bad-json.zip");
            using (FileStream fs = new(badJsonZip, FileMode.CreateNew))
            using (ZipArchive arch = new(fs, ZipArchiveMode.Create))
            {
                ZipArchiveEntry entry = arch.CreateEntry("character.json");
                using StreamWriter sw = new(entry.Open());
                sw.Write("{ invalid json : : :");
            }
            ValidationResult badJsonRes = CustomCharacterPackWriter.ImportPackFromZip(destDir, badJsonZip);
            Assert.False(badJsonRes.IsValid);
            Assert.NotEmpty(badJsonRes.Errors);

            // 3. Zip exceeding entry cap (> 64 entries)
            string tooManyEntriesZip = Path.Combine(tempDir, "too-many.zip");
            using (FileStream fs = new(tooManyEntriesZip, FileMode.CreateNew))
            using (ZipArchive arch = new(fs, ZipArchiveMode.Create))
            {
                for (int i = 0; i < 70; i++)
                {
                    ZipArchiveEntry e = arch.CreateEntry($"file_{i}.txt");
                    using StreamWriter sw = new(e.Open());
                    sw.Write("x");
                }
            }
            ValidationResult manyRes = CustomCharacterPackWriter.ImportPackFromZip(destDir, tooManyEntriesZip);
            Assert.False(manyRes.IsValid);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public unsafe void PersistentDibSurface_NaNRotationInvalidBuffersAndResizeLifecycle_HandledSafely()
    {
        const int size = 32;
        byte[] src = new byte[size * size * 4];
        int centerOffset = (((size / 2) * size) + (size / 2)) * 4;
        src[centerOffset] = 10;
        src[centerOffset + 1] = 200;
        src[centerOffset + 2] = 50;
        src[centerOffset + 3] = 255;

        using PersistentDibSurface surface = new();
        surface.EnsureSize(size, size);

        // NaN or Infinity rotation must fall back safely to unrotated blit rather than blanking the frame!
        surface.BlitFrame(src, flipHorizontal: false, rotationRadians: double.NaN);
        byte* ptr = (byte*)surface.BitsPointer;
        Assert.Equal(255, ptr[centerOffset + 3]);

        surface.BlitFrame(src, flipHorizontal: true, rotationRadians: double.PositiveInfinity);
        Assert.True(ptr[(((size / 2) * size) + (size / 2 - 1)) * 4 + 3] == 255 || ptr[centerOffset + 3] == 255);

        // Undersized & null buffers must safely no-op without throwing
        surface.BlitFrame(new byte[16], flipHorizontal: false, rotationRadians: 0.5);
        surface.BlitFrame(null!, flipHorizontal: false, rotationRadians: 0.0);

        // Rapid grow -> shrink -> reuse cycles
        surface.EnsureSize(96, 96);
        Assert.Equal(96, surface.Width);
        surface.EnsureSize(16, 16);
        Assert.Equal(16, surface.Height);

        surface.Dispose();
        Assert.Throws<ObjectDisposedException>(() => surface.EnsureSize(32, 32));
    }

    [Fact]
    public void SpriteFrameCache_CorruptPngAndOutOfBoundsCells_FailsGracefullyWithoutCrash()
    {
        string tempDir = CreateTempDir();
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "sheet.png"), [1, 2, 3, 4, 5, 6]);
            CharacterManifest manifest = new()
            {
                Id = "corrupt-sheet",
                Name = "Corrupt",
                FrameWidth = 64,
                FrameHeight = 64,
                Animations = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["idle"] = new() { Sheet = "sheet.png", Row = 0, ColStart = 0, Frames = 2 }
                }
            };

            using SpriteFrameCache cache = new();
            cache.Rebuild(new CharacterPackDescriptor(manifest, tempDir, null), 1.0, 1.0);
            Assert.False(cache.TryGetTrimmedFrame("sheet.png", 0, 0, out _));

            cache.Dispose();
            Assert.Throws<ObjectDisposedException>(() => cache.Rebuild(new CharacterPackDescriptor(manifest, tempDir, null), 1.0, 1.0));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public unsafe void SpriteFrameCache_TrimsTransparentBorders_AndBlitsFlippedAndSquashedCorrectly()
    {
        string tempDir = CreateTempDir();
        try
        {
            string sheetPath = Path.Combine(tempDir, "sheet.png");
            using (System.Drawing.Bitmap bmp = new(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.Clear(System.Drawing.Color.Transparent);
                    using System.Drawing.SolidBrush brush = new(System.Drawing.Color.FromArgb(255, 20, 180, 240));
                    g.FillRectangle(brush, 8, 12, 16, 20);
                }
                bmp.Save(sheetPath, System.Drawing.Imaging.ImageFormat.Png);
            }

            CharacterManifest manifest = new()
            {
                Id = "trim-test",
                Name = "Trim",
                FrameWidth = 64,
                FrameHeight = 64,
                Animations = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["idle"] = new() { Sheet = "sheet.png", Row = 0, ColStart = 0, Frames = 1 }
                }
            };

            using SpriteFrameCache cache = new();
            cache.Rebuild(new CharacterPackDescriptor(manifest, tempDir, null), 1.0, 1.0);
            Assert.True(cache.TryGetTrimmedFrame("sheet.png", 0, 0, out TrimmedSpriteFrame frame));
            Assert.True(frame.Width < 64 && frame.Height < 64);
            Assert.True(cache.EstimatedMemoryBytes < cache.UncompressedFullFrameBytes);
            Assert.True(cache.MemorySavedPercent > 50.0);

            using PersistentDibSurface surface = new();
            surface.EnsureSize(frame.CanvasWidth, frame.CanvasHeight);

            // Unflipped fast path places opaque pixel inside original x range [8..23]
            surface.BlitTrimmedFrame(in frame, flipHorizontal: false);
            byte* ptr = (byte*)surface.BitsPointer;
            int leftAlpha = ptr[(((20 * 64) + 14) * 4) + 3];
            int rightAlpha = ptr[(((20 * 64) + 50) * 4) + 3];
            Assert.True(leftAlpha > 200);
            Assert.Equal(0, rightAlpha);

            // Flipped fast path mirrors opaque pixel to x range [40..55]
            surface.BlitTrimmedFrame(in frame, flipHorizontal: true);
            leftAlpha = ptr[(((20 * 64) + 14) * 4) + 3];
            rightAlpha = ptr[(((20 * 64) + 50) * 4) + 3];
            Assert.Equal(0, leftAlpha);
            Assert.True(rightAlpha > 200);

            // Squashed + stretched transform with NaN rotation still renders cleanly without throwing
            surface.BlitTrimmedFrame(in frame, flipHorizontal: false, rotationRadians: double.NaN, smoothSampling: true, scaleX: 1.12, scaleY: 0.85, anchorX: 0.5, anchorY: 0.9);
            int midAlpha = ptr[(((24 * 64) + 18) * 4) + 3];
            Assert.True(midAlpha > 0);

            // Regression: activating squash/stretch during mid-air rotation must keep the center pivot continuous (no teleport jump).
            double CentroidY(double sx, double sy, double rot)
            {
                surface.BlitTrimmedFrame(in frame, flipHorizontal: false, rotationRadians: rot, smoothSampling: true, scaleX: sx, scaleY: sy, anchorX: 0.5, anchorY: 0.91);
                double sumW = 0;
                double sumY = 0;
                for (int y = 0; y < 64; y++)
                {
                    for (int x = 0; x < 64; x++)
                    {
                        byte a = ptr[(((y * 64) + x) * 4) + 3];
                        if (a > 0)
                        {
                            sumW += a;
                            sumY += y * a;
                        }
                    }
                }
                return sumW > 0 ? sumY / sumW : -1;
            }

            double cyNeutral = CentroidY(1.0, 1.0, 1.2);
            double cySquashed = CentroidY(1.08, 0.92, 1.2);
            Assert.True(cyNeutral > 0 && cySquashed > 0);
            Assert.True(Math.Abs(cyNeutral - cySquashed) < 2.5, $"Pivot jumped during rotation+squash: {cyNeutral:0.0} vs {cySquashed:0.0}");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void WindowsScreenService_ZeroAndInvalidWindowHandles_ReturnFalseCleanly()
    {
        WindowsScreenService svc = new();
        Assert.False(svc.TryGetWindowBounds(nint.Zero, out _));
        Assert.False(svc.TryGetWindowBounds(new nint(-1), out _));
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "DeskMateAdvPlatTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
