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

public sealed class FocusTimerServiceTests
{
    [Fact]
    public void QuickReminder_CountsDownSupportsPauseAndCompletesWithLabel()
    {
        FocusTimerService svc = new();
        svc.StartQuickReminder(2, "Check team message");

        FocusTimerSnapshot snap = svc.GetSnapshot();
        Assert.True(snap.IsActive);
        Assert.Equal(FocusTimerMode.QuickReminder, snap.Mode);
        Assert.Equal("Check team message", snap.Label);
        Assert.Equal(120, snap.RemainingSeconds, precision: 2);

        // Pause freezes timer cleanly.
        Assert.True(svc.TogglePause());
        Assert.Null(svc.Tick(1.0));
        Assert.Equal(120, svc.GetSnapshot().RemainingSeconds, precision: 2);

        // Resume and tick remaining 120s -> triggers QuickReminderDue exactly once.
        Assert.False(svc.TogglePause());
        FocusTimerEvent? triggered = null;
        for (int s = 0; s < 120; s++)
        {
            triggered ??= svc.Tick(1.0);
        }

        Assert.NotNull(triggered);
        Assert.Equal(FocusTimerEventKind.QuickReminderDue, triggered!.Kind);
        Assert.Equal(2, triggered.DurationMinutes);
        Assert.Equal("Check team message", triggered.Label);
        Assert.False(svc.GetSnapshot().IsActive);

        // Snooze re-arms with retained note.
        svc.SnoozeQuickReminder(5, "Check team message");
        Assert.Equal(FocusTimerMode.QuickReminder, svc.Mode);
        Assert.Equal("Check team message", svc.GetSnapshot().Label);
        Assert.Equal(300, svc.GetSnapshot().RemainingSeconds, precision: 2);
    }

    [Fact]
    public void Pomodoro_CompletesFocusIncrementsCounterAndTransitionsToBreak()
    {
        FocusTimerService svc = new();
        svc.StartPomodoro(focusMinutes: 25, breakMinutes: 5);
        Assert.Equal(FocusTimerMode.PomodoroFocus, svc.Mode);

        FocusTimerEvent? workDone = null;
        for (int s = 0; s < 25 * 60; s++)
        {
            workDone ??= svc.Tick(1.0);
        }

        Assert.NotNull(workDone);
        Assert.Equal(FocusTimerEventKind.PomodoroFocusCompleted, workDone!.Kind);
        Assert.Equal(1, workDone.CompletedPomodoros);

        svc.StartPomodoroBreak();
        Assert.Equal(FocusTimerMode.PomodoroBreak, svc.Mode);
        Assert.Equal(300, svc.GetSnapshot().RemainingSeconds, precision: 2);

        FocusTimerEvent? breakDone = null;
        for (int s = 0; s < 5 * 60; s++)
        {
            breakDone ??= svc.Tick(1.0);
        }

        Assert.NotNull(breakDone);
        Assert.Equal(FocusTimerEventKind.PomodoroBreakCompleted, breakDone!.Kind);
        Assert.False(svc.GetSnapshot().IsActive);

        svc.StartPomodoro();
        svc.Stop();
        Assert.Equal(FocusTimerMode.None, svc.Mode);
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
            Assert.Equal(9, migrated.SchemaVersion);
            Assert.Equal(60, migrated.MaxFps);
            Assert.False(migrated.HideOnFullscreen);
            Assert.Equal(ActivityFrequency.Balanced, migrated.ActivityFrequency);
            Assert.True(migrated.EnableThrowBounce);
            Assert.True(migrated.EnableCursorPlay);
            Assert.True(migrated.EnableCursorControl);
            Assert.True(migrated.EnableAudioVibe);
            Assert.Empty(migrated.SquadCharacterIds);

            migrated.SquadCharacterIds = ["a", "b", "c", "d", "e"];
            migrated.Normalize();
            Assert.Equal(AppSettings.MaxTotalPets - 1, migrated.SquadCharacterIds.Count);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AnimationPlayer_SupportsVariableGifFrameDurations_AndValidatorChecksCount()
    {
        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        manifest.Animations["special_gif"] = new AnimationClipDefinition
        {
            Sheet = "sheet.png",
            Row = 8,
            Frames = 3,
            Fps = 10,
            Loop = true,
            FrameDurationsMs = [100, 300, 150]
        };

        AnimationPlayer player = new();
        player.SetClip(manifest, "special_gif");
        Assert.Equal(0, player.CurrentFrameIndex);

        player.Advance(0.11); // > 100ms
        Assert.Equal(1, player.CurrentFrameIndex);

        player.Advance(0.25); // 0.36s total (< 400ms), still frame 1
        Assert.Equal(1, player.CurrentFrameIndex);

        player.Advance(0.06); // 0.42s total (> 400ms), moves to frame 2
        Assert.Equal(2, player.CurrentFrameIndex);

        ValidationResult ok = CharacterPackValidator.Validate(manifest, @"C:\Safe\pack");
        Assert.True(ok.IsValid);

        manifest.Animations["special_gif"].FrameDurationsMs = [100, 200]; // mismatched count (2 vs 3 frames)
        ValidationResult bad = CharacterPackValidator.Validate(manifest, @"C:\Safe\pack");
        Assert.False(bad.IsValid);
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
        JsonCharacterRepository repo = new(charsDir, ReadPngDimensions);
        IReadOnlyList<CharacterPackDescriptor> packs = repo.LoadAll(out IReadOnlyList<string> warnings);

        Assert.Empty(warnings);
        Assert.Contains(packs, p => p.Manifest.Id == "mochi-cat");
        Assert.Contains(packs, p => p.Manifest.Id == "byte-bot");
        Assert.Contains(packs, p => p.Manifest.Id == "shadow-stickman");
        Assert.Contains(packs, p => p.Manifest.Id == "rimuru-slime");

        foreach (CharacterPackDescriptor pack in packs)
        {
            Assert.True(pack.Manifest.Animations.ContainsKey("idle"));
            Assert.True(pack.Manifest.Animations.ContainsKey("walk"));
            Assert.True(pack.Manifest.Animations.ContainsKey("wave"));
            Assert.True(pack.Manifest.GetSpecialClipKeys().Count >= 1);
            Assert.True(File.Exists(Path.Combine(pack.RootDirectory, "sheet.png")));
        }

        CharacterPackDescriptor shadow = packs.Single(p => p.Manifest.Id == "shadow-stickman");
        Assert.True(shadow.Manifest.GetSpecialClipKeys().Count >= 4);
        Assert.True(shadow.Manifest.Animations["happy"].Loop);
        Assert.True(shadow.Manifest.Animations["action"].Loop);

        CharacterPackDescriptor rimuru = packs.Single(p => p.Manifest.Id == "rimuru-slime");
        Assert.Equal(24, rimuru.Manifest.Animations["walk"].Frames);
        Assert.True(rimuru.Manifest.GetSpecialClipKeys().Count >= 4);
        Assert.True(rimuru.Manifest.Animations.ContainsKey("climb"));
        Assert.False(rimuru.Manifest.Animations["surprised"].Loop);
    }

    [Fact]
    public void SpringSquashStretch_KicksOnClickAndSettlesBackToNeutral()
    {
        CharacterManifest manifest = new()
        {
            Id = "spring-test",
            Name = "Spring",
            FrameWidth = 128,
            FrameHeight = 128,
            Animations = new(StringComparer.OrdinalIgnoreCase)
            {
                ["idle"] = new() { Sheet = "sheet.png", Row = 0, ColStart = 0, Frames = 4, Fps = 8, Loop = true },
                ["happy"] = new() { Sheet = "sheet.png", Row = 1, ColStart = 0, Frames = 4, Fps = 8, Loop = true }
            }
        };
        MonitorDescriptor mon = new("DISPLAY1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 1.0, true);
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true };
        PetStateMachine fsm = new(manifest, settings, mon, new SystemRandomSource());

        Assert.Equal(1.0, fsm.CurrentPose.ScaleX, precision: 3);
        Assert.Equal(1.0, fsm.CurrentPose.ScaleY, precision: 3);

        fsm.HandleClick();
        PetPose kicked = fsm.Step(0.03, mon);
        Assert.True(fsm.IsSpringActive);
        Assert.NotEqual(1.0, kicked.ScaleY);
        Assert.InRange(kicked.ScaleY, 0.78, 1.22);
        Assert.InRange(kicked.ScaleX, 0.85, 1.18);

        for (int i = 0; i < 120; i++)
        {
            fsm.Step(0.016, mon);
        }

        PetPose settled = fsm.CurrentPose;
        Assert.False(fsm.IsSpringActive);
        Assert.Equal(1.0, settled.ScaleX, precision: 3);
        Assert.Equal(1.0, settled.ScaleY, precision: 3);
    }

    [Fact]
    public void OptionalLifecycleClips_PlayRunLoadingLieDownAndWakeUpNatively()
    {
        CharacterManifest manifest = new()
        {
            Id = "lifecycle-test",
            Name = "Lifecycle",
            FrameWidth = 128,
            FrameHeight = 128,
            Animations = new(StringComparer.OrdinalIgnoreCase)
            {
                ["idle"] = new() { Sheet = "sheet.png", Row = 0, ColStart = 0, Frames = 4, Fps = 8, Loop = true },
                ["walk"] = new() { Sheet = "sheet.png", Row = 1, ColStart = 0, Frames = 4, Fps = 12, Loop = true },
                ["run"] = new() { Sheet = "sheet.png", Row = 2, ColStart = 0, Frames = 4, Fps = 20, Loop = true },
                ["sit"] = new() { Sheet = "sheet.png", Row = 3, ColStart = 0, Frames = 4, Fps = 8, Loop = true },
                ["sleep"] = new() { Sheet = "sheet.png", Row = 4, ColStart = 0, Frames = 4, Fps = 8, Loop = true },
                ["loading"] = new() { Sheet = "sheet.png", Row = 5, ColStart = 0, Frames = 4, Fps = 10, Loop = true },
                ["lie_down"] = new() { Sheet = "sheet.png", Row = 6, ColStart = 0, Frames = 4, Fps = 10, Loop = false },
                ["wake_up"] = new() { Sheet = "sheet.png", Row = 7, ColStart = 0, Frames = 4, Fps = 10, Loop = false }
            }
        };

        MonitorDescriptor mon = new("DISPLAY1", new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 1.0, true);
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = false,
            ActivityFrequency = ActivityFrequency.Lively
        };
        FakeRandomSource rng = new() { FixedDouble = 0.95 }; // Always picks Sleep from Idle
        PetStateMachine fsm = new(manifest, settings, mon, rng);

        // 1. OS busy cursor toggles loading clip seamlessly while idle
        PetPose busyPose = fsm.Step(0.05, mon, isSystemBusy: true);
        Assert.Equal("loading", busyPose.ClipKey);
        PetPose backToIdle = fsm.Step(0.05, mon, isSystemBusy: false);
        Assert.Equal("idle", backToIdle.ClipKey);

        // 2. Natural Idle -> Sleep plays lie_down first, then sleep, then wake_up, then idle
        HashSet<string> seen = [];
        for (int i = 0; i < 300; i++)
        {
            PetPose p = fsm.Step(0.05, mon);
            seen.Add(p.ClipKey);
            if (seen.Contains("lie_down") && seen.Contains("sleep") && seen.Contains("wake_up") && p.ClipKey == "idle" && fsm.State == PetState.Idle)
            {
                break;
            }
        }
        Assert.Contains("lie_down", seen);
        Assert.Contains("sleep", seen);
        Assert.Contains("wake_up", seen);

        // 3. Autonomous cursor chase selects dedicated 'run' clip instead of plain 'walk'
        AppSettings chaseSettings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = false,
            ActivityFrequency = ActivityFrequency.Lively
        };
        FakeRandomSource chaseRng = new() { FixedDouble = 0.10 }; // Picks Walk + cursor chase
        PetStateMachine chaseFsm = new(manifest, chaseSettings, mon, chaseRng);
        CursorSnapshot farCursor = new(chaseFsm.BottomCenterX - 300, mon.WorkArea.Bottom - 10, 0, IsValid: true);
        bool sawRun = false;
        for (int i = 0; i < 120; i++)
        {
            PetPose p = chaseFsm.Step(0.05, mon, cursor: farCursor, allowCursorControl: false);
            if (p.ClipKey == "run")
            {
                sawRun = true;
                break;
            }
        }
        Assert.True(sawRun);
    }

    private static (int Width, int Height)? ReadPngDimensions(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        Span<byte> header = stackalloc byte[24];
        using FileStream fs = File.OpenRead(path);
        if (fs.Read(header) < 24)
        {
            return null;
        }

        int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
        int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
        return (width, height);
    }
}
