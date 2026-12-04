using DeskMate.Core.Engine;
using DeskMate.Core.Models;
using DeskMate.Core.Services;
using DeskMate.Core.Validation;

namespace DeskMate.Core.Tests;

internal sealed class SeededRandomSource(int seed) : IRandomSource
{
    private readonly Random _rng = new(seed);

    public double NextDouble() => _rng.NextDouble();
    public int NextInt(int minInclusive, int maxExclusive) => _rng.Next(minInclusive, maxExclusive);
}

public sealed class AdversarialAndStressTests
{
    [Fact]
    public void NonFiniteInputs_NeverPoisonStateMachineTimersOrAnimation()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        MonitorDescriptor badMonitor = new("BAD", new ScreenRect(0, 0, 1920, 1080), new ScreenRect(0, 0, 1920, 1032), double.NaN, true);
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableCursorControl = true, EnableCursorPlay = true };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new SeededRandomSource(42));

        // Poison attempt 1: NaN / Infinity / Negative dt and NaN CursorSnapshot / Audio
        CursorSnapshot badCursor = new(double.NaN, double.PositiveInfinity, double.NaN, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: double.NaN);
        fsm.Step(double.NaN, badMonitor, cursor: badCursor, audioPeakLevel: double.NaN);
        fsm.Step(double.PositiveInfinity, monitor, cursor: badCursor, audioPeakLevel: double.NegativeInfinity);
        fsm.Step(-5.0, monitor);

        AssertFinitePose(fsm);

        // Poison attempt 2: PlaceAt and UpdateDrag with non-finite values
        fsm.PlaceAt(double.NaN, double.NegativeInfinity, facingRight: true, monitor);
        AssertFinitePose(fsm);

        fsm.StartDrag(double.NaN, double.PositiveInfinity);
        fsm.UpdateDrag(double.NaN, double.PositiveInfinity, double.NaN);
        fsm.UpdateDrag(500, 500, -1.0);
        fsm.EndDrag(badMonitor, secondsSinceLastMove: double.NaN);
        AssertFinitePose(fsm);

        // FocusTimerService must resist NaN / negative dt without firing prematurely or poisoning state
        FocusTimerService focus = new();
        focus.StartQuickReminder(2, "Stand up");
        Assert.Null(focus.Tick(double.NaN));
        Assert.Null(focus.Tick(double.PositiveInfinity));
        Assert.Null(focus.Tick(-2.0));
        Assert.True(focus.GetSnapshot().IsActive);
        Assert.Equal(120.0, focus.GetSnapshot().RemainingSeconds, precision: 2);

        // BreakReminderService must resist NaN / negative dt
        BreakReminderService brk = new();
        brk.Configure(enabled: true, intervalMinutes: 10, resetOnSleep: true);
        Assert.False(brk.Tick(double.NaN));
        Assert.False(brk.Tick(double.PositiveInfinity));
        Assert.False(brk.Tick(-1.0));
        Assert.Equal(600.0, brk.SecondsUntilNextReminder, precision: 2);

        // AnimationPlayer must resist NaN / Infinity dt & speedMultiplier
        AnimationPlayer anim = new();
        anim.SetClip(TestFixtures.CreateSampleManifest(), "walk");
        Assert.False(anim.Advance(double.NaN, double.NaN));
        Assert.False(anim.Advance(double.PositiveInfinity, double.PositiveInfinity));
        Assert.False(anim.Advance(-0.5, -2.0));
        anim.Advance(0.25, 1.0);
        Assert.True(anim.CurrentFrameIndex > 0);

        // PetSquadCoordinator must resist NaN dt without bricking cooldowns
        PetStateMachine companion = new(TestFixtures.CreateSampleManifest(), settings, monitor, new SeededRandomSource(99));
        fsm.PlaceAt(500, 500, facingRight: true, monitor);
        companion.PlaceAt(510, 500, facingRight: false, monitor);
        PetSquadCoordinator squad = new(new SeededRandomSource(77));
        fsm.UpdateDrag(500, 500, 0.02);
        fsm.EndDrag(monitor);
        PetStateMachine[] pair = [fsm, companion];
        squad.Update(double.NaN, pair, monitor, settings);
        squad.Update(0.05, pair, monitor, settings);
        AssertFinitePose(fsm);
        AssertFinitePose(companion);
    }

    [Fact]
    public void DegenerateSmallMonitorAndLargeScale_NeverThrowsClampException()
    {
        // Tiny screen where FrameWidth * Scale * Dpi > WorkArea.Width and FrameHeight * Scale * Dpi * 0.5 > WorkArea.Height
        MonitorDescriptor tinyMonitor = new("TINY", new ScreenRect(0, 0, 180, 140), new ScreenRect(0, 0, 180, 110), 2.0, true);
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            Scale = 2.0,
            EnableGravity = true,
            AllowWallClimb = true,
            EnableThrowBounce = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };

        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, tinyMonitor, new SeededRandomSource(12));
        AssertFinitePose(fsm);

        fsm.StartDrag(90, 50);
        fsm.UpdateDrag(90, 20, 0.016);
        fsm.UpdateDrag(170, 5, 0.016);
        fsm.EndDrag(tinyMonitor);
        AssertFinitePose(fsm);

        CursorSnapshot centerCursor = new(90, 55, SpeedPxPerSec: 0, IsValid: true);
        for (int i = 0; i < 400; i++)
        {
            fsm.Step(0.025, tinyMonitor, cursor: centerCursor);
            AssertFinitePose(fsm);
            if (fsm.DesiredCursorPosition is (double cx, double cy))
            {
                Assert.True(double.IsFinite(cx) && double.IsFinite(cy));
            }
        }
    }

    [Theory]
    [InlineData(0.20, CursorInteractionStyle.ThrowArc)]
    [InlineData(0.50, CursorInteractionStyle.ShoveSlide)]
    [InlineData(0.85, CursorInteractionStyle.Carry)]
    public void FloatingWindowCursorGrab_StaysBoundedOnWindowSurfaceInsteadOfRunningOffTaskbarWidth(
        double fixedRandom,
        CursorInteractionStyle expectedStyle)
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            PerchOnWindows = true,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };

        // Elevated narrow window near center of monitor: top at Y = 420, X = [620..900] (280px wide).
        ScreenRect winRect = new(620, 420, 900, 780);
        WindowPlatformInfo[] winInfos = [new WindowPlatformInfo(new nint(0xBEEF), winRect)];
        ScreenRect[] winRects = [winRect];

        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = fixedRandom });
        fsm.PlaceAt(740, 420, facingRight: true, monitor);
        fsm.StartDrag(740, 415);
        fsm.UpdateDrag(740, 420, 0.02);
        fsm.EndDrag(monitor, winRects, secondsSinceLastMove: 0.25, winInfos);

        Assert.Equal(new nint(0xBEEF), fsm.AttachedWindowHandle);
        Assert.Equal(420, fsm.BottomCenterY, precision: 2);

        // Wait out StartDrag's 8s safety cooldown cleanly with cursor absent, staying perched on the window.
        for (int i = 0; i < 180; i++)
        {
            fsm.Step(0.05, monitor, winRects, winInfos, winInfos[0], cursor: null);
            Assert.NotEqual(PetState.Fall, fsm.State);
        }

        // Now place a stationary cursor near the middle of the window top -> pet must sprint/grab ONLY within window bounds!
        CursorSnapshot winCursor = new(770, 390, SpeedPxPerSec: 0, IsValid: true);
        for (int i = 0; i < 120 && !fsm.IsControllingCursor; i++)
        {
            fsm.Step(0.04, monitor, winRects, winInfos, winInfos[0], cursor: winCursor);
            Assert.NotEqual(PetState.Fall, fsm.State);
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.Equal(expectedStyle, fsm.ActiveCursorStyle);

        (double halfW, _) = fsm.GetCollisionExtents(monitor.DpiScale);
        for (int i = 0; i < 80 && fsm.IsControllingCursor; i++)
        {
            CursorSnapshot follow = fsm.DesiredCursorPosition is (double tx, double ty)
                ? new CursorSnapshot(tx, ty, SpeedPxPerSec: 0, IsValid: true)
                : winCursor;

            fsm.Step(0.03, monitor, winRects, winInfos, winInfos[0], cursor: follow);
            Assert.NotEqual(PetState.Fall, fsm.State);
            Assert.InRange(fsm.BottomCenterX, winRect.Left + halfW - 2.0, winRect.Right - halfW + 2.0);
        }

        // Also verify anonymous windowPlatforms (Handle = 0) never falls back to full monitor bounds during cursor sprint/grab.
        PetStateMachine rectOnlyFsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = fixedRandom });
        rectOnlyFsm.PlaceAt(740, 420, facingRight: true, monitor);
        CursorSnapshot rectWinCursor = new(820, 390, SpeedPxPerSec: 0, IsValid: true);
        for (int i = 0; i < 120 && !rectOnlyFsm.IsControllingCursor; i++)
        {
            rectOnlyFsm.Step(0.04, monitor, winRects, cursor: rectWinCursor);
            Assert.NotEqual(PetState.Fall, rectOnlyFsm.State);
            Assert.InRange(rectOnlyFsm.BottomCenterX, winRect.Left + halfW - 2.0, winRect.Right - halfW + 2.0);
        }

        Assert.True(rectOnlyFsm.IsControllingCursor);
    }

    [Fact]
    public void CursorLeapNearTopCeiling_StaysFocusedWithoutRandomHorizontalBounce()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableThrowBounce = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };

        // FixedDouble = 0.2 -> would inject negative random bounce delta (-0.3 * 480) if ceiling bounce isn't suppressed during leap!
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.2 });
        fsm.PlaceAt(900, monitor.WorkArea.Bottom, facingRight: true, monitor);
        CursorSnapshot ceilingCursor = new(900, monitor.WorkArea.Top + 26, SpeedPxPerSec: 0, IsValid: true);

        bool caughtHigh = false;
        for (int i = 0; i < 160; i++)
        {
            fsm.Step(0.025, monitor, cursor: ceilingCursor);
            if (fsm.IsControllingCursor)
            {
                caughtHigh = true;
                break;
            }
            Assert.InRange(Math.Abs(fsm.BottomCenterX - 900.0), 0, 95.0);
        }

        Assert.True(caughtHigh);
    }

    [Theory]
    [InlineData(0.20, false, "AnyButtonDown")]
    [InlineData(0.20, true, "ClickThrough")]
    [InlineData(0.20, true, "Pinned")]
    [InlineData(0.20, true, "DisableControl")]
    [InlineData(0.20, true, "NullCursor")]
    [InlineData(0.20, true, "UserFlick")]
    [InlineData(0.50, true, "AnyButtonDown")]
    [InlineData(0.50, true, "ClickThrough")]
    [InlineData(0.50, true, "Pinned")]
    [InlineData(0.50, true, "DisableControl")]
    [InlineData(0.50, true, "NullCursor")]
    [InlineData(0.50, true, "UserFlick")]
    [InlineData(0.85, false, "AnyButtonDown")]
    [InlineData(0.85, false, "Pinned")]
    [InlineData(0.85, false, "UserFlick")]
    public void CursorControl_ImmediateAbortWithinSingleTick_AcrossAllPhasesAndInterrupts(
        double fixedRandom,
        bool waitUntilLaunched,
        string interruptKind)
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };

        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = fixedRandom });
        fsm.PlaceAt(360, monitor.WorkArea.Bottom, facingRight: true, monitor);
        CursorSnapshot idleCursor = new(385, monitor.WorkArea.Bottom - 40, SpeedPxPerSec: 0, IsValid: true);

        for (int i = 0; i < 20 && !fsm.IsControllingCursor; i++)
        {
            fsm.Step(0.05, monitor, cursor: idleCursor);
        }
        Assert.True(fsm.IsControllingCursor);

        double curX = fsm.DesiredCursorPosition!.Value.X;
        double curY = fsm.DesiredCursorPosition.Value.Y;
        int advanceTicks = waitUntilLaunched ? 16 : 4; // 0.40s (in-flight) vs 0.10s (windup/contact)
        for (int i = 0; i < advanceTicks && fsm.IsControllingCursor; i++)
        {
            CursorSnapshot follow = new(curX, curY, SpeedPxPerSec: 0, IsValid: true);
            fsm.Step(0.025, monitor, cursor: follow);
            if (fsm.DesiredCursorPosition is (double nx, double ny))
            {
                curX = nx;
                curY = ny;
            }
        }

        Assert.True(fsm.IsControllingCursor);

        CursorSnapshot? interruptCursor = new(curX, curY, SpeedPxPerSec: 0, IsValid: true);
        switch (interruptKind)
        {
            case "AnyButtonDown":
                interruptCursor = new(curX, curY, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: true);
                break;
            case "ClickThrough":
                settings.ClickThrough = true;
                fsm.ApplySettings(settings, monitor);
                break;
            case "Pinned":
                settings.MovementMode = MovementMode.Pinned;
                fsm.ApplySettings(settings, monitor);
                break;
            case "DisableControl":
                settings.EnableCursorControl = false;
                fsm.ApplySettings(settings, monitor);
                break;
            case "NullCursor":
                interruptCursor = null;
                break;
            case "UserFlick":
                interruptCursor = new(curX + 40, curY - 15, SpeedPxPerSec: 1800, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 25.0);
                break;
        }

        fsm.Step(0.02, monitor, cursor: interruptCursor);
        Assert.False(fsm.IsControllingCursor);
        Assert.Equal(CursorInteractionStyle.None, fsm.ActiveCursorStyle);
        Assert.Null(fsm.DesiredCursorPosition);
    }

    [Theory]
    [InlineData(101, 1.0, false)]
    [InlineData(202, 1.25, true)]
    [InlineData(303, 1.5, false)]
    [InlineData(404, 2.0, true)]
    public void MultiSeedChaosFuzz_FourPetSquadWithDynamicWindowsAndCursor_PreservesAllInvariants(
        int seed,
        double dpiScale,
        bool leftSecondaryMonitor)
    {
        Random rng = new(seed);
        ScreenRect bounds = leftSecondaryMonitor
            ? new ScreenRect(-1920, 0, 0, 1080)
            : new ScreenRect(0, 0, 1920, 1080);
        ScreenRect work = leftSecondaryMonitor
            ? new ScreenRect(-1920, 0, 0, 1032)
            : new ScreenRect(0, 0, 1920, 1032);
        MonitorDescriptor monitor = new(@"\\.\DISPLAY_FUZZ", bounds, work, dpiScale, true);

        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            ActivityFrequency = ActivityFrequency.Lively,
            Scale = 0.45 + (rng.NextDouble() * 0.8),
            WalkSpeedDipPerSec = 95.0,
            EnableGravity = true,
            PerchOnWindows = true,
            AllowWallClimb = true,
            EnableThrowBounce = true,
            EnableCursorPlay = true,
            EnableCursorControl = true,
            EnableAudioVibe = true
        };

        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        PetStateMachine[] pets =
        [
            new(manifest, settings, monitor, new SeededRandomSource(seed + 1)),
            new(manifest, settings, monitor, new SeededRandomSource(seed + 2)),
            new(manifest, settings, monitor, new SeededRandomSource(seed + 3)),
            new(manifest, settings, monitor, new SeededRandomSource(seed + 4))
        ];

        for (int i = 0; i < pets.Length; i++)
        {
            pets[i].PlaceAt(work.Left + 250 + (i * 350), work.Bottom, i % 2 == 0, monitor);
        }

        PetSquadCoordinator coordinator = new(new SeededRandomSource(seed + 5));

        double cursorX = work.Left + 600;
        double cursorY = work.Bottom - 200;
        PetStateMachine? cursorOwner = null;
        double pad = 24.0 * Math.Max(0.5, dpiScale);

        WindowPlatformInfo[] winInfos =
        [
            new(new nint(1001), new ScreenRect(work.Left + 200, work.Top + 360, work.Left + 740, work.Top + 760)),
            new(new nint(1002), new ScreenRect(work.Left + 980, work.Top + 480, work.Left + 1580, work.Top + 880))
        ];
        ScreenRect[] winRects = [winInfos[0].Bounds, winInfos[1].Bounds];

        for (int tick = 0; tick < 1800; tick++)
        {
            double dt = 0.015 + (rng.NextDouble() * 0.035);

            // Periodically move window 1001 horizontally & toggle window 1002 visibility
            if (tick % 40 == 0)
            {
                int shift = rng.Next(-20, 21);
                ScreenRect prev = winInfos[0].Bounds;
                int left = Math.Clamp(prev.Left + shift, work.Left + 40, work.Right - 600);
                winInfos[0] = new WindowPlatformInfo(winInfos[0].Handle, new ScreenRect(left, prev.Top, left + 540, prev.Bottom));
                winRects[0] = winInfos[0].Bounds;
            }

            IReadOnlyList<WindowPlatformInfo> activeWins = (tick / 120) % 2 == 0 ? winInfos : [winInfos[0]];
            IReadOnlyList<ScreenRect> activeRects = activeWins.Select(w => w.Bounds).ToArray();

            double speed = 0;
            if (cursorOwner is null && tick % 25 == 0)
            {
                double dx = (rng.NextDouble() - 0.5) * 400;
                double dy = (rng.NextDouble() - 0.5) * 300;
                cursorX = Math.Clamp(cursorX + dx, work.Left + pad, work.Right - pad);
                cursorY = Math.Clamp(cursorY + dy, work.Top + pad, work.Bottom - pad);
                speed = Math.Sqrt((dx * dx) + (dy * dy)) / dt;
            }

            CursorSnapshot snap = new(cursorX, cursorY, speed, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            double audioPeak = rng.NextDouble() < 0.2 ? rng.NextDouble() : 0.0;

            if (cursorOwner is not null && !cursorOwner.IsControllingCursor)
            {
                cursorOwner = null;
            }

            for (int p = 0; p < pets.Length; p++)
            {
                PetStateMachine pet = pets[p];
                WindowPlatformInfo? attachedState = pet.AttachedWindowHandle != nint.Zero
                    ? activeWins.FirstOrDefault(w => w.Handle == pet.AttachedWindowHandle)
                    : null;

                bool allowCursor = cursorOwner is null || ReferenceEquals(cursorOwner, pet);
                double prevX = pet.BottomCenterX;
                PetState prevState = pet.State;

                pet.Step(dt, monitor, activeRects, activeWins, attachedState, snap, audioPeak, allowCursor);

                AssertFinitePose(pet);
                Assert.True(Math.Abs(pet.VelocityX) <= 3200.0 * dpiScale);
                Assert.True(Math.Abs(pet.VelocityY) <= 3200.0 * dpiScale);

                if (prevState == PetState.Walk && pet.State == PetState.Walk && !pet.IsRidingMovingWindow)
                {
                    // Walk movement speed cannot exceed max sprint (3.15x * walkSpeed * dpi * dt) + generous epsilon.
                    double maxAllowed = (settings.WalkSpeedDipPerSec * dpiScale * 3.25 * Math.Min(dt, 0.10)) + 2.0;
                    Assert.True(Math.Abs(pet.BottomCenterX - prevX) <= maxAllowed,
                        $"Seed {seed} tick {tick} pet {p}: unexpected walk jump {Math.Abs(pet.BottomCenterX - prevX)} > {maxAllowed}");
                }

                if (cursorOwner is null && pet.IsControllingCursor)
                {
                    cursorOwner = pet;
                }
            }

            coordinator.Update(dt, pets, monitor, settings);

            int owners = pets.Count(p => p.IsControllingCursor);
            Assert.InRange(owners, 0, 1);

            if (cursorOwner is { IsControllingCursor: true } owner && owner.DesiredCursorPosition is (double tx, double ty))
            {
                Assert.InRange(tx, work.Left + pad - 0.5, work.Right - pad + 0.5);
                Assert.InRange(ty, work.Top + pad - 0.5, work.Bottom - pad + 0.5);
                cursorX = tx;
                cursorY = ty;
            }
            else if (cursorOwner is { IsControllingCursor: false })
            {
                cursorOwner = null;
            }
        }
    }

    [Fact]
    public void ValidationSettingsAndDialogue_RejectCorruptNaNAnchorsNullClipsTraversalAndBlankDialogues()
    {
        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        manifest.Anchor = new ManifestAnchor { X = double.NaN, Y = 0.94 };
        ValidationResult nanAnchorResult = CharacterPackValidator.Validate(manifest, @"C:\Safe\pack");
        Assert.False(nanAnchorResult.IsValid);

        manifest.Anchor = new ManifestAnchor { X = 0.5, Y = 0.94 };
        manifest.Animations["idle"] = null!;
        ValidationResult nullClipResult = CharacterPackValidator.Validate(manifest, @"C:\Safe\pack");
        Assert.False(nullClipResult.IsValid);

        AppSettings dirty = new()
        {
            ActiveCharacterId = "../system32",
            SquadCharacterIds = ["mochi-cat", "..\\evil", "byte-bot", "mochi-cat", "extra-ignored"],
            Scale = double.NaN,
            Opacity = double.PositiveInfinity,
            WalkSpeedDipPerSec = -500,
            SavedX = double.NaN,
            SavedY = double.PositiveInfinity,
            HasSavedPosition = true
        };
        dirty.Normalize();
        Assert.Equal("mochi-cat", dirty.ActiveCharacterId);
        Assert.Equal(["mochi-cat", "byte-bot", "mochi-cat"], dirty.SquadCharacterIds);
        Assert.False(dirty.HasSavedPosition);
        Assert.Equal(0.65, dirty.Scale);
        Assert.Equal(1.0, dirty.Opacity);
        Assert.Equal(30.0, dirty.WalkSpeedDipPerSec);

        // Blank custom dialogue pool must safely fall back to non-blank default lines
        CharacterManifest blankDialogueManifest = TestFixtures.CreateSampleManifest();
        blankDialogueManifest.Dialogues["vi"] = new CharacterDialogueSet
        {
            Click = ["   ", "\t", null!]
        };
        DialogueEngine dialogue = new(new FakeClock(), new FakeRandomSource { FixedInt = 0 });
        string picked = dialogue.PickLine(blankDialogueManifest, AppLanguage.Vi, DialogueCategory.Click);
        Assert.False(string.IsNullOrWhiteSpace(picked));

        // HasAnySpecialClip & GetSpecialClipKeys reflect dynamic clip additions cleanly
        CharacterManifest noSpecials = TestFixtures.CreateSampleManifest(includeActionAndWave: false);
        Assert.False(noSpecials.HasAnySpecialClip());
        Assert.Empty(noSpecials.GetSpecialClipKeys());
        noSpecials.Animations["special_spin"] = new AnimationClipDefinition { Sheet = "sheet.png", Row = 8, Frames = 2, Fps = 10 };
        Assert.True(noSpecials.HasAnySpecialClip());
        Assert.Equal(["special_spin"], noSpecials.GetSpecialClipKeys());

        // Switching mid-walk or mid-cursor-control to an idle-only pack cancels cursor control and stops moonwalking.
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), new AppSettings { EnableCursorControl = true, EnableCursorPlay = true }, TestFixtures.PrimaryMonitor1080(), new FakeRandomSource { FixedDouble = 0.2 });
        fsm.PlaceAt(400, TestFixtures.PrimaryMonitor1080().WorkArea.Bottom, true, TestFixtures.PrimaryMonitor1080());
        CursorSnapshot hover = new(420, TestFixtures.PrimaryMonitor1080().WorkArea.Bottom - 40, 0, IsValid: true);
        for (int i = 0; i < 20 && !fsm.IsControllingCursor; i++)
        {
            fsm.Step(0.05, TestFixtures.PrimaryMonitor1080(), cursor: hover);
        }
        Assert.True(fsm.IsControllingCursor);

        CharacterManifest idleOnly = new()
        {
            Id = "statue",
            Name = "Statue",
            Animations = new(StringComparer.OrdinalIgnoreCase) { ["idle"] = new() { Sheet = "sheet.png", Row = 0, Frames = 2, Fps = 4 } }
        };
        fsm.SetCharacter(idleOnly);
        Assert.False(fsm.IsControllingCursor);
        Assert.NotEqual(PetState.Walk, fsm.State);
        Assert.Equal(0.0, fsm.VelocityX);
    }

    private static void AssertFinitePose(PetStateMachine fsm)
    {
        PetPose p = fsm.CurrentPose;
        Assert.True(double.IsFinite(p.BottomCenterX), $"BottomCenterX not finite: {p.BottomCenterX}");
        Assert.True(double.IsFinite(p.BottomCenterY), $"BottomCenterY not finite: {p.BottomCenterY}");
        Assert.True(double.IsFinite(p.RotationRadians), $"RotationRadians not finite: {p.RotationRadians}");
        Assert.True(double.IsFinite(fsm.VelocityX), $"VelocityX not finite: {fsm.VelocityX}");
        Assert.True(double.IsFinite(fsm.VelocityY), $"VelocityY not finite: {fsm.VelocityY}");
    }
}
