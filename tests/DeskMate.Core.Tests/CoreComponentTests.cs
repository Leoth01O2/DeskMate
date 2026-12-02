using DeskMate.Core.Engine;
using DeskMate.Core.Models;
using DeskMate.Core.Services;
using DeskMate.Core.Validation;

namespace DeskMate.Core.Tests;

public sealed class BreakReminderServiceTests
{
    [Fact]
    public void FiresReminderAfterConfiguredMinutes_AndSupportsSnoozeAndReset()
    {
        BreakReminderService svc = new();
        svc.Configure(enabled: true, intervalMinutes: 5, resetOnSleep: true);

        bool fired = false;
        for (int s = 0; s < 300; s++)
        {
            fired |= svc.Tick(1.0);
        }

        Assert.True(fired);
        Assert.Equal(0, svc.SecondsUntilNextReminder);

        svc.Snooze(5);
        Assert.InRange(svc.SecondsUntilNextReminder, 299, 300);

        // Should not fire early.
        Assert.False(svc.Tick(1.0));

        svc.AcknowledgeAndReset();
        Assert.InRange(svc.SecondsUntilNextReminder, 299, 300);
    }

    [Fact]
    public void OnSystemResume_ResetsCounterAfterLongSleep()
    {
        BreakReminderService svc = new();
        svc.Configure(enabled: true, intervalMinutes: 10, resetOnSleep: true);

        for (int s = 0; s < 400; s++)
        {
            svc.Tick(1.0);
        }

        Assert.True(svc.SecondsUntilNextReminder < 250);
        svc.OnSystemResume(TimeSpan.FromMinutes(15));
        Assert.Equal(600, svc.SecondsUntilNextReminder);
    }
}

public sealed class AnimationAndDialogueTests
{
    [Fact]
    public void OneShotClip_StopsAtLastFrameAndMarksCompleted()
    {
        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        AnimationPlayer player = new();
        player.SetClip(manifest, "happy"); // 4 frames at 12 fps (~0.333s)

        for (int i = 0; i < 10; i++)
        {
            player.Advance(0.05);
        }

        Assert.True(player.IsOneShotCompleted);
        Assert.Equal(3, player.CurrentFrameIndex);
    }

    [Fact]
    public void DialogueEngine_AvoidsImmediateRepeatsAndFormatsBreakMinutes()
    {
        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        DialogueEngine engine = new(new FakeClock(), new FakeRandomSource { FixedInt = 0 });

        string line1 = engine.PickLine(manifest, AppLanguage.Vi, DialogueCategory.Click);
        string line2 = engine.PickLine(manifest, AppLanguage.Vi, DialogueCategory.Click);
        Assert.NotEqual(line1, line2);

        string brk = engine.PickLine(manifest, AppLanguage.En, DialogueCategory.BreakReminder, breakMinutes: 30);
        Assert.Contains("30", brk, StringComparison.Ordinal);
    }
}

public sealed class PackValidationAndSettingsTests
{
    [Fact]
    public void Validator_RejectsPathTraversalAndOversizedSheets()
    {
        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        manifest.Animations["idle"].Sheet = @"..\..\secret.png";

        ValidationResult result = CharacterPackValidator.Validate(manifest, @"C:\Safe\pack");
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("escapes", StringComparison.OrdinalIgnoreCase));

        manifest.Animations["idle"].Sheet = "sheet.png";
        ValidationResult tooBig = CharacterPackValidator.Validate(manifest, @"C:\Safe\pack", _ => (16384, 16384));
        Assert.False(tooBig.IsValid);
    }

    [Fact]
    public void SettingsStore_HandlesCorruptJsonAndNormalizesOutOfRangeValues()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "DeskMateTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            JsonSettingsStore store = new(settingsPath);

            File.WriteAllText(settingsPath, "{ invalid json !!!");
            AppSettings recovered = store.Load();
            Assert.Equal("mochi-cat", recovered.ActiveCharacterId);
            Assert.Equal(45, recovered.BreakIntervalMinutes);

            recovered.Scale = 99;
            recovered.BreakIntervalMinutes = 1;
            recovered.MaxFps = 999;
            store.Save(recovered);

            AppSettings reloaded = store.Load();
            Assert.Equal(2.0, reloaded.Scale);
            Assert.Equal(5, reloaded.BreakIntervalMinutes);
            Assert.Equal(120, reloaded.MaxFps);

            // Schema v1/v2 settings migrate smoothly to 60 FPS and always-on-top defaults (HideOnFullscreen = false).
            File.WriteAllText(settingsPath, "{\"schemaVersion\":1,\"maxFps\":30,\"hideOnFullscreen\":true}");
            AppSettings migrated = store.Load();
            Assert.Equal(3, migrated.SchemaVersion);
            Assert.Equal(60, migrated.MaxFps);
            Assert.False(migrated.HideOnFullscreen);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ShippedCharacterPacks_AllLoadAndPassValidation()
    {
        string? dir = AppContext.BaseDirectory;
        string? repoRoot = null;
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir, "assets", "characters")))
            {
                repoRoot = dir;
                break;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }

        Assert.NotNull(repoRoot);
        string charsDir = Path.Combine(repoRoot!, "assets", "characters");
        JsonCharacterRepository repo = new(charsDir);
        IReadOnlyList<CharacterPackDescriptor> packs = repo.LoadAll(out IReadOnlyList<string> warnings);

        Assert.Empty(warnings);
        Assert.Contains(packs, p => p.Manifest.Id == "mochi-cat");
        Assert.Contains(packs, p => p.Manifest.Id == "byte-bot");
        Assert.Contains(packs, p => p.Manifest.Id == "shadow-stickman");

        foreach (CharacterPackDescriptor pack in packs)
        {
            Assert.True(pack.Manifest.Animations.ContainsKey("idle"));
            Assert.True(pack.Manifest.Animations.ContainsKey("walk"));
            Assert.True(pack.Manifest.Animations.ContainsKey("wave"));
            Assert.True(File.Exists(Path.Combine(pack.RootDirectory, "sheet.png")));
        }
    }
}
