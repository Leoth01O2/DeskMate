using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using DeskMate.Core.Models;
using DeskMate.Core.Services;
using DeskMate.Core.Validation;
using DeskMate.Platform.Windows.Importing;
using DeskMate.Platform.Windows.Rendering;

namespace DeskMate.Platform.Tests;

public sealed class CharacterImporterAndWriterTests
{
    [Fact]
    public void SanitizeCharacterId_RemovesAccentsAndInvalidCharacters()
    {
        Assert.Equal("meo-muop-pro", CustomCharacterPackWriter.SanitizeCharacterId("  Mèo Mướp Pro!! "));
        Assert.Equal("a-pet", CustomCharacterPackWriter.SanitizeCharacterId("a"));
        Assert.Equal("custom-pet", CustomCharacterPackWriter.SanitizeCharacterId("   "));
        Assert.Equal("doi-hinh-123", CustomCharacterPackWriter.SanitizeCharacterId("Đội Hình 123"));
    }

    [Fact]
    public void ImportAnimatedGif_DecodesFramesAndPreservesTiming()
    {
        string tempDir = CreateTempDir();
        try
        {
            string gifPath = Path.Combine(tempDir, "dance.gif");
            byte[] gifBytes = BuildMinimalTwoFrameAnimatedGif(delayCsFrame0: 8, delayCsFrame1: 16);
            File.WriteAllBytes(gifPath, gifBytes);

            using ImportedAnimationClip clip = AnimatedAssetImporter.ImportFromFile(gifPath, RenderHint.Smooth);

            Assert.Equal(2, clip.Frames.Count);
            Assert.NotNull(clip.FrameDurationsMs);
            Assert.Equal(80, clip.FrameDurationsMs![0]);
            Assert.Equal(160, clip.FrameDurationsMs[1]);
            Assert.All(clip.Frames, f =>
            {
                Assert.Equal(ImportedAnimationClip.CellSize, f.Width);
                Assert.Equal(ImportedAnimationClip.CellSize, f.Height);
            });
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ImportSpriteStripAndNaturalSequence_NormalizesAndCapsToMaxFrames()
    {
        string tempDir = CreateTempDir();
        try
        {
            string stripPath = Path.Combine(tempDir, "strip.png");
            using (Bitmap strip = new(512, 128, PixelFormat.Format32bppArgb))
            {
                using Graphics g = Graphics.FromImage(strip);
                g.Clear(Color.Transparent);
                for (int i = 0; i < 4; i++)
                {
                    using SolidBrush b = new(Color.FromArgb(255, 40 + i * 50, 90, 220));
                    g.FillRectangle(b, (i * 128) + 20, 20, 88, 96);
                }
                strip.Save(stripPath, ImageFormat.Png);
            }

            (int sugCols, int sugRows) = AnimatedAssetImporter.SuggestSpriteGrid(stripPath);
            Assert.Equal(4, sugCols);
            Assert.Equal(1, sugRows);

            using ImportedAnimationClip stripClip = AnimatedAssetImporter.ImportFromFile(stripPath, RenderHint.Pixel, columns: sugCols, rows: sugRows);
            Assert.Equal(4, stripClip.Frames.Count);

            // Create 40 numbered PNG files and confirm downsampling caps cleanly at 32 frames with natural numeric sort order.
            List<string> seqPaths = [];
            for (int n = 1; n <= 40; n++)
            {
                string fp = Path.Combine(tempDir, $"frame_{n}.png");
                using Bitmap bmp = new(64, 64, PixelFormat.Format32bppArgb);
                using Graphics g = Graphics.FromImage(bmp);
                g.Clear(Color.Transparent);
                g.FillEllipse(Brushes.Crimson, 8, 8, 48, 48);
                bmp.Save(fp, ImageFormat.Png);
                seqPaths.Add(fp);
            }

            using ImportedAnimationClip seqClip = AnimatedAssetImporter.ImportFromImageSequence(seqPaths, RenderHint.Smooth, fps: 20);
            Assert.Equal(ImportedAnimationClip.MaxFramesPerClip, seqClip.Frames.Count);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SaveAndDeletePack_ProducesValidReloadablePackAndBlocksTraversal()
    {
        string tempDir = CreateTempDir();
        try
        {
            CustomCharacterPackRequest req = new()
            {
                Id = "test-hero",
                Name = "Test Hero",
                Author = "UnitTest",
                DescriptionVi = "Nhân vật test",
                DescriptionEn = "Test character",
                RenderHint = RenderHint.Smooth,
                DefaultScale = 0.70
            };

            req.Clips["idle"] = CreateSolidClip(2, Color.SteelBlue, allowFlipX: true);
            req.Clips["walk"] = CreateSolidClip(3, Color.ForestGreen, allowFlipX: false);
            req.Clips["walkLeft"] = CreateSolidClip(3, Color.DarkGreen, allowFlipX: false);
            req.Clips["climb"] = CreateSolidClip(2, Color.Coral, allowFlipX: true);
            req.Clips["happy"] = CreateSolidClip(2, Color.Gold, allowFlipX: true);
            req.Clips["action"] = CreateSolidClip(2, Color.MediumPurple, allowFlipX: true);
            req.Clips["special_1"] = CreateSolidClip(3, Color.DeepPink, allowFlipX: true);
            req.Specials.Add("special_1");
            req.Dialogues["vi"] = new CharacterDialogueSet { Idle = ["Thằng khác ngại tán em, tại.. ngán anh."] };
            req.Dialogues["en"] = new CharacterDialogueSet { Idle = ["Main character energy ✨"] };

            ValidationResult saved = CustomCharacterPackWriter.SavePack(tempDir, req);
            foreach (ImportedAnimationClip clip in req.Clips.Values)
            {
                clip.Dispose();
            }

            Assert.True(saved.IsValid, string.Join("; ", saved.Errors));
            Assert.NotNull(saved.Descriptor);
            Assert.True(File.Exists(Path.Combine(tempDir, "test-hero", "sheet.png")));
            Assert.True(File.Exists(Path.Combine(tempDir, "test-hero", "preview.png")));
            Assert.True(File.Exists(Path.Combine(tempDir, "test-hero", "character.json")));

            JsonCharacterRepository repo = new(tempDir, SpriteFrameCache.ProbeImageDimensions);
            IReadOnlyList<CharacterPackDescriptor> loaded = repo.LoadAll(out IReadOnlyList<string> warnings);
            Assert.Empty(warnings);
            CharacterPackDescriptor pack = Assert.Single(loaded);
            Assert.False(pack.Manifest.Animations["walkLeft"].AllowFlipX);
            Assert.Single(pack.Manifest.GetSpecialClipKeys());

            Assert.False(CustomCharacterPackWriter.DeleteUserPack(tempDir, @"..\outside"));
            Assert.True(CustomCharacterPackWriter.DeleteUserPack(tempDir, "test-hero"));
            Assert.False(Directory.Exists(Path.Combine(tempDir, "test-hero")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public unsafe void PersistentDibSurface_BlitFrameWithRotationAndFlip_PreservesOpaqueCenterAndTransparency()
    {
        const int size = 64;
        byte[] src = new byte[size * size * 4];
        // Draw solid orange 20x20 square in center (22..42)
        for (int y = 22; y < 42; y++)
        {
            for (int x = 22; x < 42; x++)
            {
                int i = ((y * size) + x) * 4;
                src[i] = 40;
                src[i + 1] = 140;
                src[i + 2] = 250;
                src[i + 3] = 255;
            }
        }

        using PersistentDibSurface surface = new();
        surface.EnsureSize(size, size);
        surface.BlitFrame(src, flipHorizontal: true, rotationRadians: Math.PI / 4.0, smoothSampling: true);

        byte* ptr = (byte*)surface.BitsPointer;
        Assert.NotEqual(nint.Zero, (nint)ptr);

        // Center pixel stays opaque while corner stays transparent after 45-degree rotation.
        int centerAlpha = ptr[(((size / 2) * size) + (size / 2)) * 4 + 3];
        int cornerAlpha = ptr[3];
        Assert.True(centerAlpha >= 240);
        Assert.Equal(0, cornerAlpha);
    }

    [Fact]
    public void ExportAndImportZip_PreservesAnchorAndBlocksZipSlip()
    {
        string sourceRoot = CreateTempDir();
        string destRoot = CreateTempDir();
        string zipPath = Path.Combine(sourceRoot, "custom-anchor.deskmate.zip");
        string evilZip = Path.Combine(sourceRoot, "evil-slip.zip");
        try
        {
            CustomCharacterPackRequest req = new()
            {
                Id = "zip-hero",
                Name = "Zip Hero",
                AnchorY = 0.865
            };
            req.Clips["idle"] = CreateSolidClip(2, Color.Teal, allowFlipX: true);
            ValidationResult created = CustomCharacterPackWriter.SavePack(sourceRoot, req);
            foreach (ImportedAnimationClip clip in req.Clips.Values) clip.Dispose();

            Assert.True(created.IsValid);
            Assert.NotNull(created.Descriptor);
            CustomCharacterPackWriter.ExportPackToZip(created.Descriptor!, zipPath);
            Assert.True(File.Exists(zipPath));

            ValidationResult firstImport = CustomCharacterPackWriter.ImportPackFromZip(destRoot, zipPath);
            Assert.True(firstImport.IsValid, string.Join("; ", firstImport.Errors));
            Assert.Equal("zip-hero", firstImport.Descriptor!.Manifest.Id);
            Assert.Equal(0.865, firstImport.Descriptor.Manifest.Anchor.Y, precision: 3);

            // Duplicate import generates non-colliding ID automatically.
            ValidationResult duplicateImport = CustomCharacterPackWriter.ImportPackFromZip(destRoot, zipPath);
            Assert.True(duplicateImport.IsValid);
            Assert.Equal("zip-hero-2", duplicateImport.Descriptor!.Manifest.Id);

            // Crafted Zip-Slip archive must be rejected safely without extracting outside staging.
            using (FileStream fs = new(evilZip, FileMode.CreateNew))
            using (ZipArchive arch = new(fs, ZipArchiveMode.Create))
            {
                ZipArchiveEntry entry = arch.CreateEntry("../../pwned.txt");
                using StreamWriter sw = new(entry.Open());
                sw.Write("malicious");
            }

            ValidationResult blocked = CustomCharacterPackWriter.ImportPackFromZip(destRoot, evilZip);
            Assert.False(blocked.IsValid);
            Assert.Contains(blocked.Errors, e => e.Contains("unsafe", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
            Directory.Delete(destRoot, recursive: true);
        }
    }

    private static ImportedAnimationClip CreateSolidClip(int frames, Color color, bool allowFlipX)
    {
        List<Bitmap> list = [];
        for (int i = 0; i < frames; i++)
        {
            Bitmap bmp = new(ImportedAnimationClip.CellSize, ImportedAnimationClip.CellSize, PixelFormat.Format32bppArgb);
            using Graphics g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            using SolidBrush b = new(color);
            g.FillEllipse(b, 64, 40, 128, 180);
            list.Add(bmp);
        }

        return new ImportedAnimationClip(list)
        {
            Fps = 12,
            Loop = true,
            AllowFlipX = allowFlipX,
            SourceSummary = "unit-test"
        };
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "DeskMatePlatformTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Builds a valid raw GIF89a 2-frame stream with distinct Graphic Control Extension delays.</summary>
    private static byte[] BuildMinimalTwoFrameAnimatedGif(ushort delayCsFrame0, ushort delayCsFrame1)
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms);

        // GIF89a Header + 16x16 Logical Screen Descriptor (Global Color Table 2 colors)
        w.Write("GIF89a"u8);
        w.Write((ushort)16);
        w.Write((ushort)16);
        w.Write((byte)0x80); // GCT present, 1 bit/pixel (2 entries)
        w.Write((byte)0);    // Background color index
        w.Write((byte)0);    // Aspect ratio
        w.Write([0, 0, 0, 255, 64, 64]); // Index 0: black/transparent, Index 1: coral

        // Netscape 2.0 loop extension
        w.Write((byte)0x21); w.Write((byte)0xFF); w.Write((byte)11);
        w.Write("NETSCAPE2.0"u8);
        w.Write((byte)3); w.Write((byte)1); w.Write((ushort)0); w.Write((byte)0);

        WriteGifFrame(w, delayCsFrame0, colorIndex: 1);
        WriteGifFrame(w, delayCsFrame1, colorIndex: 1);

        w.Write((byte)0x3B); // GIF Trailer
        return ms.ToArray();
    }

    private static void WriteGifFrame(BinaryWriter w, ushort delayCs, byte colorIndex)
    {
        // Graphic Control Extension (disposal=2, transparent index=0)
        w.Write((byte)0x21); w.Write((byte)0xF9); w.Write((byte)4);
        w.Write((byte)0x09); // disposal=2 + transparent flag
        w.Write(delayCs);
        w.Write((byte)0);    // transparent color index 0
        w.Write((byte)0);

        // Image Descriptor (0,0 2x2)
        w.Write((byte)0x2C);
        w.Write((ushort)0); w.Write((ushort)0);
        w.Write((ushort)2); w.Write((ushort)2);
        w.Write((byte)0);

        // LZW minimal code size = 2: Clear(4), index*4, EOI(5)
        w.Write((byte)2);
        byte[] lzw = Pack3BitCodes([4, colorIndex, colorIndex, colorIndex, colorIndex, 5]);
        w.Write((byte)lzw.Length);
        w.Write(lzw);
        w.Write((byte)0);
    }

    private static byte[] Pack3BitCodes(int[] codes)
    {
        List<byte> bytes = [];
        int bitBuffer = 0;
        int bitCount = 0;
        foreach (int code in codes)
        {
            bitBuffer |= (code & 0x7) << bitCount;
            bitCount += 3;
            while (bitCount >= 8)
            {
                bytes.Add((byte)(bitBuffer & 0xFF));
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }
        if (bitCount > 0)
        {
            bytes.Add((byte)(bitBuffer & 0xFF));
        }
        return [.. bytes];
    }
}
