using DeskMate.Core.Engine;
using DeskMate.Core.Models;
using DeskMate.Core.Services;

namespace DeskMate.Core.Tests;

internal sealed class FakeRandomSource : IRandomSource
{
    public double FixedDouble { get; set; } = 0.25;
    public int FixedInt { get; set; }

    public double NextDouble() => FixedDouble;
    public int NextInt(int minInclusive, int maxExclusive) => Math.Clamp(FixedInt, minInclusive, Math.Max(minInclusive, maxExclusive - 1));
}

internal sealed class FakeClock : IClock
{
    public DateTimeOffset LocalNow { get; set; } = new(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(7));
}

internal static class TestFixtures
{
    public static MonitorDescriptor PrimaryMonitor1080() => new(
        @"\\.\DISPLAY1",
        new ScreenRect(0, 0, 1920, 1080),
        new ScreenRect(0, 0, 1920, 1032),
        1.0,
        true);

    public static CharacterManifest CreateSampleManifest(bool includeActionAndWave = true)
    {
        CharacterManifest manifest = new()
        {
            SchemaVersion = 1,
            Id = "sample-pet",
            Name = "Sample Pet",
            FrameWidth = 256,
            FrameHeight = 256,
            DefaultScale = 0.5,
            Animations = new(StringComparer.OrdinalIgnoreCase)
            {
                ["idle"] = new() { Sheet = "sheet.png", Row = 0, Frames = 4, Fps = 6, Loop = true },
                ["walk"] = new() { Sheet = "sheet.png", Row = 1, Frames = 6, Fps = 12, Loop = true },
                ["sit"] = new() { Sheet = "sheet.png", Row = 2, Frames = 4, Fps = 4, Loop = true },
                ["sleep"] = new() { Sheet = "sheet.png", Row = 3, Frames = 4, Fps = 2, Loop = true },
                ["happy"] = new() { Sheet = "sheet.png", Row = 4, Frames = 4, Fps = 12, Loop = false },
                ["surprised"] = new() { Sheet = "sheet.png", Row = 5, Frames = 3, Fps = 12, Loop = false },
                ["drag"] = new() { Sheet = "sheet.png", Row = 6, Frames = 4, Fps = 10, Loop = true },
                ["fall"] = new() { Sheet = "sheet.png", Row = 7, Frames = 4, Fps = 12, Loop = true }
            }
        };

        if (includeActionAndWave)
        {
            manifest.Animations["action"] = new() { Sheet = "sheet.png", Row = 8, Frames = 6, Fps = 12, Loop = false };
            manifest.Animations["wave"] = new() { Sheet = "sheet.png", Row = 9, Frames = 4, Fps = 8, Loop = true };
            manifest.Animations["climb"] = new() { Sheet = "sheet.png", Row = 10, Frames = 8, Fps = 18, Loop = true };
        }

        return manifest;
    }
}

public sealed class PetStateMachineTests
{
    [Fact]
    public void PinnedMode_NeverTransitionsIntoWalk()
    {
        AppSettings settings = new() { MovementMode = MovementMode.Pinned };
        FakeRandomSource rng = new() { FixedDouble = 0.1 }; // Normally triggers Walk in FreeRoam
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, TestFixtures.PrimaryMonitor1080(), rng);

        double startX = fsm.BottomCenterX;
        for (int i = 0; i < 200; i++)
        {
            fsm.Step(0.05, TestFixtures.PrimaryMonitor1080());
            Assert.NotEqual(PetState.Walk, fsm.State);
        }

        Assert.Equal(startX, fsm.BottomCenterX);
    }

    [Fact]
    public void DragAndReleaseInAir_FallsWithGravityAndLandsOnWorkAreaBottom()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource());

        fsm.StartDrag(fsm.BottomCenterX, fsm.BottomCenterY - 40);
        Assert.Equal(PetState.Drag, fsm.State);

        fsm.UpdateDrag(500, 300, 0.05);
        fsm.EndDrag(monitor);
        Assert.Equal(PetState.Fall, fsm.State);

        bool landed = false;
        for (int i = 0; i < 120; i++)
        {
            fsm.Step(0.05, monitor);
            if (fsm.State == PetState.Idle)
            {
                landed = true;
                break;
            }
        }

        Assert.True(landed);
        Assert.Equal(PetState.Idle, fsm.State);
        Assert.Equal(monitor.WorkArea.Bottom, fsm.BottomCenterY);
    }

    [Fact]
    public void ClampsHugeDeltaTime_AfterSystemSleep_WithoutTeleportingOutOfBounds()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.1 });

        // Simulate 2-hour sleep jump on single tick.
        PetPose pose = fsm.Step(7200.0, monitor);
        Assert.True(pose.BottomCenterX >= monitor.WorkArea.Left && pose.BottomCenterX <= monitor.WorkArea.Right);
        Assert.True(pose.BottomCenterY <= monitor.WorkArea.Bottom);
    }

    [Fact]
    public void PettingOscillation_TriggersHappyAndPetDialogue()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), new AppSettings(), monitor, new FakeRandomSource());
        DialogueCategory? fired = null;
        fsm.InteractionTriggered += e => fired = e.Category;

        fsm.NotifyMouseHoverMove(100);
        fsm.NotifyMouseHoverMove(130);
        fsm.NotifyMouseHoverMove(100);
        fsm.NotifyMouseHoverMove(135);
        fsm.NotifyMouseHoverMove(95);

        Assert.Equal(PetState.Happy, fsm.State);
        Assert.Equal(DialogueCategory.Pet, fired);
    }

    [Fact]
    public void BreakReminderTrigger_EntersWaveState()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), new AppSettings(), monitor, new FakeRandomSource());
        bool triggeredBreak = false;
        fsm.InteractionTriggered += e => triggeredBreak = e.IsBreakReminder;

        fsm.TriggerBreakReminder();

        Assert.Equal(PetState.Wave, fsm.State);
        Assert.True(triggeredBreak);
    }

    [Fact]
    public void DragAndReleaseAboveWindow_LandsOnWindowTopAndFallsWhenWindowClosed()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true, PerchOnWindows = true };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource());

        ScreenRect[] windows = [new ScreenRect(300, 420, 1100, 900)];

        fsm.StartDrag(fsm.BottomCenterX, fsm.BottomCenterY - 30);
        fsm.UpdateDrag(650, 220, 0.05);
        fsm.EndDrag(monitor, windows, secondsSinceLastMove: 0.10);
        Assert.Equal(PetState.Fall, fsm.State);

        bool landedOnWindow = false;
        for (int i = 0; i < 80; i++)
        {
            fsm.Step(0.05, monitor, windows);
            if (fsm.State == PetState.Idle && Math.Abs(fsm.BottomCenterY - 420) <= 1.0)
            {
                landedOnWindow = true;
                break;
            }
        }

        Assert.True(landedOnWindow);

        // When window disappears/minimizes, pet should detect missing floor and fall cleanly.
        fsm.Step(0.05, monitor, []);
        Assert.Equal(PetState.Fall, fsm.State);
    }

    [Fact]
    public void DragAndReleaseAgainstScreenEdge_EntersClimbState()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true, AllowWallClimb = true };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource());

        fsm.StartDrag(fsm.BottomCenterX, fsm.BottomCenterY - 30);
        fsm.UpdateDrag(monitor.WorkArea.Right - 4, 650, 0.05);
        fsm.EndDrag(monitor, []);

        Assert.Equal(PetState.Climb, fsm.State);
        double yBefore = fsm.BottomCenterY;
        fsm.Step(0.10, monitor, []);
        Assert.True(fsm.BottomCenterY < yBefore);
    }

    [Fact]
    public void DoubleClick_CyclesMultipleSpecialClips_WithoutImmediateRepeatAndStaysUnderFiveSeconds()
    {
        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        manifest.Animations["action"] = new() { Sheet = "sheet.png", Row = 8, Frames = 10, Fps = 10, Loop = true };
        manifest.Animations["special_cards"] = new() { Sheet = "sheet.png", Row = 9, Frames = 10, Fps = 10, Loop = true };
        manifest.Specials = ["action", "special_cards"];

        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        PetStateMachine fsm = new(manifest, new AppSettings(), monitor, new FakeRandomSource { FixedInt = 0 });

        fsm.HandleDoubleClick();
        Assert.Equal(PetState.Action, fsm.State);
        string firstClip = fsm.CurrentPose.ClipKey;

        fsm.HandleDoubleClick();
        Assert.Equal(PetState.Action, fsm.State);
        string secondClip = fsm.CurrentPose.ClipKey;

        Assert.NotEqual(firstClip, secondClip);

        // Verify the looping special completes naturally before 5.0 seconds.
        for (int i = 0; i < 100; i++)
        {
            fsm.Step(0.05, monitor);
            if (fsm.State == PetState.Idle)
            {
                break;
            }
        }

        Assert.Equal(PetState.Idle, fsm.State);
    }

    [Fact]
    public void SeparateLeftWalkAndClimbClips_DisableMirrorFlipXWhenMovingLeft()
    {
        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        manifest.Animations["walkLeft"] = new() { Sheet = "sheet.png", Row = 1, Frames = 6, Fps = 12, Loop = true, AllowFlipX = false };
        manifest.Animations["climbLeft"] = new() { Sheet = "sheet.png", Row = 10, Frames = 8, Fps = 18, Loop = true, AllowFlipX = false };

        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        // FixedDouble = 0.0 -> walk target at left margin of taskbar/edge
        PetStateMachine fsm = new(manifest, new AppSettings(), monitor, new FakeRandomSource { FixedDouble = 0.0 });
        fsm.SummonToCenter(monitor);

        // Step past Happy/Idle into Walk toward left margin
        for (int i = 0; i < 120 && fsm.State != PetState.Walk; i++)
        {
            fsm.Step(0.05, monitor);
        }

        Assert.Equal(PetState.Walk, fsm.State);
        fsm.Step(0.05, monitor);
        Assert.False(fsm.FacingRight);
        Assert.Equal("walkLeft", fsm.CurrentPose.ClipKey);
        Assert.False(fsm.CurrentClipAllowsFlipX);

        // Drag and release on left wall -> climbLeft without AllowFlipX
        fsm.StartDrag(fsm.BottomCenterX, fsm.BottomCenterY - 20);
        fsm.UpdateDrag(monitor.WorkArea.Left + 4, 600, 0.05);
        fsm.EndDrag(monitor, []);
        Assert.Equal(PetState.Climb, fsm.State);
        Assert.False(fsm.FacingRight);
        Assert.Equal("climbLeft", fsm.CurrentPose.ClipKey);
        Assert.False(fsm.CurrentClipAllowsFlipX);
    }

    [Fact]
    public void ActivityFrequency_LivelyChoosesSpecialActionWhileRelaxedRestsMore()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        CharacterManifest manifest = TestFixtures.CreateSampleManifest();
        // Roll = 0.55 selects Action in Lively/Balanced free roam (< 0.44 + 0.30/0.40), whereas Relaxed enters Sit (< 0.38 + 0.16 + 0.30).
        FakeRandomSource rng = new() { FixedDouble = 0.55 };

        PetStateMachine lively = new(manifest, new AppSettings { ActivityFrequency = ActivityFrequency.Lively }, monitor, rng);
        for (int i = 0; i < 60 && lively.State == PetState.Idle; i++)
        {
            lively.Step(0.05, monitor);
        }
        Assert.Equal(PetState.Action, lively.State);

        PetStateMachine relaxed = new(manifest, new AppSettings { ActivityFrequency = ActivityFrequency.Relaxed }, monitor, rng);
        for (int i = 0; i < 160 && relaxed.State == PetState.Idle; i++)
        {
            relaxed.Step(0.05, monitor);
        }
        Assert.Equal(PetState.Sit, relaxed.State);
    }

    [Fact]
    public void IdleOnlyCharacter_NeverSlidesIntoWalkState()
    {
        CharacterManifest idleOnly = new()
        {
            Id = "idle-only",
            Name = "Idle Only",
            Animations = new(StringComparer.OrdinalIgnoreCase)
            {
                ["idle"] = new() { Sheet = "sheet.png", Row = 0, Frames = 4, Fps = 8, Loop = true }
            }
        };

        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        PetStateMachine fsm = new(idleOnly, new AppSettings(), monitor, new FakeRandomSource { FixedDouble = 0.05 });
        double startX = fsm.BottomCenterX;

        for (int i = 0; i < 200; i++)
        {
            fsm.Step(0.05, monitor);
            Assert.NotEqual(PetState.Walk, fsm.State);
        }

        Assert.Equal(startX, fsm.BottomCenterX);
    }

    [Fact]
    public void StrongThrow_LaunchesFastSpinsAndBouncesOffWallsAndFloor()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true, EnableThrowBounce = true, AllowWallClimb = false };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.5 });

        fsm.StartDrag(900, 600);
        // Simulate rapid rightward & upward flick (~3000 px/s right, ~1200 px/s up)
        fsm.UpdateDrag(945, 582, 0.015);
        fsm.UpdateDrag(990, 564, 0.015);
        fsm.UpdateDrag(1035, 546, 0.015);
        fsm.EndDrag(monitor, []);

        Assert.Equal(PetState.Fall, fsm.State);

        bool sawSpin = false;
        bool bouncedOffRightWall = false;
        double maxX = 0;

        for (int i = 0; i < 160; i++)
        {
            PetPose pose = fsm.Step(0.02, monitor);
            maxX = Math.Max(maxX, pose.BottomCenterX);
            if (Math.Abs(pose.RotationRadians) > 0.25)
            {
                sawSpin = true;
            }

            if (pose.BottomCenterX < maxX - 80.0)
            {
                bouncedOffRightWall = true;
            }
        }

        Assert.True(sawSpin);
        Assert.True(bouncedOffRightWall);
    }

    [Fact]
    public void ThrowBounceDisabled_DropsWithoutRotationOrWallBounce()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true, EnableThrowBounce = false };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource());

        fsm.StartDrag(900, 500);
        fsm.UpdateDrag(960, 480, 0.015);
        fsm.UpdateDrag(1020, 460, 0.015);
        fsm.EndDrag(monitor, []);

        Assert.Equal(PetState.Fall, fsm.State);
        double xAtRelease = fsm.BottomCenterX;

        for (int i = 0; i < 40; i++)
        {
            PetPose pose = fsm.Step(0.02, monitor);
            Assert.Equal(0.0, pose.RotationRadians);
            Assert.Equal(xAtRelease, pose.BottomCenterX, precision: 2);
        }
    }

    [Fact]
    public void GentleBounceNearEdge_CatchesWallToClimb()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true, EnableThrowBounce = true, AllowWallClimb = true };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.5 });

        // Lift pet to mid-screen then toss gently toward right wall (~450 px/s) so post-bounce speed catches edge to climb.
        fsm.StartDrag(fsm.BottomCenterX, fsm.BottomCenterY - 20);
        fsm.UpdateDrag(monitor.WorkArea.Right - 140, 500, 0.05);
        fsm.UpdateDrag(monitor.WorkArea.Right - 134, 498, 0.015);
        fsm.UpdateDrag(monitor.WorkArea.Right - 127, 496, 0.015);
        fsm.UpdateDrag(monitor.WorkArea.Right - 120, 494, 0.015);
        fsm.EndDrag(monitor, []);

        bool caughtWall = false;
        for (int i = 0; i < 80; i++)
        {
            fsm.Step(0.02, monitor);
            if (fsm.State == PetState.Climb)
            {
                caughtWall = true;
                Assert.Equal(0.0, fsm.CurrentPose.RotationRadians);
                break;
            }
        }

        Assert.True(caughtWall);
    }

    [Fact]
    public void WindowRider_FollowsGentleWindowMove_AndEjectsWhenShaken()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true, PerchOnWindows = true, EnableThrowBounce = true };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.5 });

        nint hwnd = new(0x12345);
        WindowPlatformInfo[] infos = [new WindowPlatformInfo(hwnd, new ScreenRect(300, 450, 1100, 900))];

        // Place gently above window top and release to attach.
        fsm.StartDrag(fsm.BottomCenterX, fsm.BottomCenterY - 20);
        fsm.UpdateDrag(650, 448, 0.05);
        fsm.EndDrag(monitor, null, 0.2, infos);
        Assert.Equal(hwnd, fsm.AttachedWindowHandle);
        Assert.Equal(450, fsm.BottomCenterY);
        double xStart = fsm.BottomCenterX;

        // Move window gently right + down (+30, +20) over 0.1s -> pet rides smoothly without detaching.
        for (int s = 1; s <= 5; s++)
        {
            ScreenRect moved = new(300 + (s * 6), 450 + (s * 4), 1100 + (s * 6), 900 + (s * 4));
            fsm.Step(0.02, monitor, null, infos, new WindowPlatformInfo(hwnd, moved));
        }

        Assert.Equal(hwnd, fsm.AttachedWindowHandle);
        Assert.True(fsm.IsRidingMovingWindow);
        Assert.Equal(xStart + 30, fsm.BottomCenterX, precision: 1);
        Assert.Equal(470, fsm.BottomCenterY, precision: 1);

        // Shake window rapidly left -> right -> left (> 1000 px/s) -> pet ejects off window!
        ScreenRect leftShake = new(290, 470, 1090, 920);   // -40 px in 0.02s (-2000 px/s)
        fsm.Step(0.02, monitor, null, infos, new WindowPlatformInfo(hwnd, leftShake));
        ScreenRect rightShake = new(340, 470, 1140, 920);  // +50 px in 0.02s (+2500 px/s)
        fsm.Step(0.02, monitor, null, infos, new WindowPlatformInfo(hwnd, rightShake));
        ScreenRect backShake = new(295, 470, 1095, 920);   // -45 px in 0.02s (-2250 px/s)
        fsm.Step(0.02, monitor, null, infos, new WindowPlatformInfo(hwnd, backShake));

        Assert.Equal(nint.Zero, fsm.AttachedWindowHandle);
        Assert.Equal(PetState.Fall, fsm.State);
        Assert.True(fsm.BottomCenterY < 470);
    }

    [Fact]
    public void WindowRider_DetachesAndFallsWhenWindowMinimizedOrClosed()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true, PerchOnWindows = true };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource());

        nint hwnd = new(0xABCD);
        WindowPlatformInfo[] infos = [new WindowPlatformInfo(hwnd, new ScreenRect(300, 450, 1100, 900))];
        fsm.StartDrag(fsm.BottomCenterX, fsm.BottomCenterY - 20);
        fsm.UpdateDrag(650, 448, 0.05);
        fsm.EndDrag(monitor, null, 0.2, infos);
        Assert.Equal(hwnd, fsm.AttachedWindowHandle);

        // Simulate window disappearing (sentinel handle zero returned from TryGetWindowBounds).
        fsm.Step(0.02, monitor, null, [], new WindowPlatformInfo(nint.Zero, default));
        Assert.Equal(nint.Zero, fsm.AttachedWindowHandle);
        Assert.Equal(PetState.Fall, fsm.State);
    }

    [Fact]
    public void CursorPlay_FastSwipeTriggersDodge_AndAutonomousChaseStopsBesideCursor()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = false
        };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.05 });

        // Fast horizontal swipe directly over pet (> 1650 px/s) triggers dodge hop!
        double startX = fsm.BottomCenterX;
        fsm.Step(0.02, monitor, null, null, null, new CursorSnapshot(startX - 4, fsm.BottomCenterY - 24, SpeedPxPerSec: 2200, IsValid: true));
        Assert.Equal(PetState.Fall, fsm.State);

        // Settle back onto taskbar and step idle timer down to trigger Cursor Chase toward target cursor.
        for (int i = 0; i < 60 && fsm.State != PetState.Idle; i++)
        {
            fsm.Step(0.05, monitor);
        }
        Assert.Equal(PetState.Idle, fsm.State);

        double targetCursorX = 500;
        CursorSnapshot steadyCursor = new(targetCursorX, monitor.WorkArea.Bottom - 20, SpeedPxPerSec: 10, IsValid: true);
        for (int i = 0; i < 80 && fsm.State == PetState.Idle; i++)
        {
            fsm.Step(0.05, monitor, null, null, null, steadyCursor);
        }

        Assert.Equal(PetState.Walk, fsm.State);

        // Step walk until completion; pet stops beside cursor (~44px offset) rather than underneath it.
        for (int i = 0; i < 160 && fsm.State == PetState.Walk; i++)
        {
            fsm.Step(0.05, monitor, null, null, null, steadyCursor);
        }

        double distToCursor = Math.Abs(fsm.BottomCenterX - targetCursorX);
        Assert.InRange(distToCursor, 25, 70);
    }

    [Fact]
    public void AudioBeatVibe_BouncesVisuallyOnBeatWithoutShiftingGround_AndStopsWhenSilentOrDisabled()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.Pinned, EnableAudioVibe = true };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource());

        double groundedY = fsm.BottomCenterY;

        // Baseline silence followed by strong beat peak triggers visual lift & subtle tilt while logical floor position stays anchored.
        fsm.Step(0.02, monitor, audioPeakLevel: 0.01);
        PetPose vibingPose = default;
        for (int i = 0; i < 6; i++)
        {
            vibingPose = fsm.Step(0.02, monitor, audioPeakLevel: 0.72);
        }

        Assert.True(fsm.IsAudioVibing);
        Assert.Equal(groundedY, fsm.BottomCenterY);
        Assert.True(vibingPose.BottomCenterY < groundedY);
        Assert.True(Math.Abs(vibingPose.RotationRadians) > 0.005);

        // Returning to silence settles visual lift & rotation cleanly back to 0.
        PetPose settled = default;
        for (int i = 0; i < 90; i++)
        {
            settled = fsm.Step(0.02, monitor, audioPeakLevel: 0.0);
        }

        Assert.False(fsm.IsAudioVibing);
        Assert.Equal(groundedY, settled.BottomCenterY, precision: 2);
        Assert.Equal(0.0, settled.RotationRadians, precision: 3);

        // Disabling EnableAudioVibe immediately suppresses beat response even at full amplitude.
        settings.EnableAudioVibe = false;
        fsm.ApplySettings(settings, monitor);
        PetPose disabledPose = fsm.Step(0.02, monitor, audioPeakLevel: 0.95);
        Assert.False(fsm.IsAudioVibing);
        Assert.Equal(groundedY, disabledPose.BottomCenterY);
        Assert.Equal(0.0, disabledPose.RotationRadians);
    }

    [Fact]
    public void MultiPetSquad_ThrowCollisionKnocksCompanion_AndCrossingPathsTriggersGreeting()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new() { MovementMode = MovementMode.FreeRoam, EnableGravity = true, EnableThrowBounce = true };
        PetStateMachine thrownPet = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.25 });
        PetStateMachine standingPet = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.25 });
        PetSquadCoordinator squad = new(new FakeRandomSource { FixedDouble = 0.25 });

        thrownPet.PlaceAt(550, monitor.WorkArea.Bottom - 25, facingRight: true, monitor);
        standingPet.PlaceAt(745, monitor.WorkArea.Bottom, facingRight: false, monitor);

        // Throw pet A briskly from the left into standing pet B's collision hitbox.
        thrownPet.StartDrag(550, monitor.WorkArea.Bottom - 25);
        thrownPet.UpdateDrag(578, monitor.WorkArea.Bottom - 30, 0.015);
        thrownPet.UpdateDrag(608, monitor.WorkArea.Bottom - 35, 0.015);
        thrownPet.UpdateDrag(640, monitor.WorkArea.Bottom - 35, 0.015);
        thrownPet.EndDrag(monitor, []);

        bool knocked = false;
        for (int i = 0; i < 20; i++)
        {
            thrownPet.Step(0.02, monitor);
            standingPet.Step(0.02, monitor);
            squad.Update(0.02, [thrownPet, standingPet], monitor, settings);
            if (standingPet.State == PetState.Fall && standingPet.VelocityX > 0)
            {
                knocked = true;
                break;
            }
        }

        Assert.True(knocked);

        // Next place both on taskbar approaching each other to trigger a friendly greeting encounter.
        squad.Reset();
        thrownPet.PlaceAt(260, monitor.WorkArea.Bottom, facingRight: true, monitor);
        standingPet.PlaceAt(800, monitor.WorkArea.Bottom, facingRight: false, monitor);

        for (int i = 0; i < 160 && thrownPet.State != PetState.Walk; i++)
        {
            thrownPet.Step(0.05, monitor);
        }

        Assert.Equal(PetState.Walk, thrownPet.State);

        // Position companion right ahead of the walking pet and evaluate social encounter.
        double dirSign = thrownPet.FacingRight ? 1.0 : -1.0;
        standingPet.PlaceAt(thrownPet.BottomCenterX + (dirSign * 36.0), monitor.WorkArea.Bottom, facingRight: !thrownPet.FacingRight, monitor);
        squad.Update(0.02, [thrownPet, standingPet], monitor, settings);

        Assert.True(thrownPet.State is PetState.Wave or PetState.Action or PetState.Happy);
        Assert.True(standingPet.State is PetState.Wave or PetState.Action or PetState.Happy);
        Assert.Equal(thrownPet.BottomCenterX < standingPet.BottomCenterX, thrownPet.FacingRight);
        Assert.Equal(standingPet.BottomCenterX < thrownPet.BottomCenterX, standingPet.FacingRight);
    }

    [Fact]
    public void CursorControl_PushAndTugMovesDesiredCursor_AndUserMouseMoveShakesPetOff()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = false,
            EnableCursorControl = true
        };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.2 });

        // Place pet on left side with cursor resting steadily right in front of it.
        fsm.PlaceAt(420, monitor.WorkArea.Bottom, facingRight: true, monitor);
        CursorSnapshot restingCursor = new(448, monitor.WorkArea.Bottom - 45, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false);

        // If user holds mouse button down, pet must NEVER hijack cursor.
        CursorSnapshot buttonHeldCursor = restingCursor with { AnyButtonDown = true };
        for (int i = 0; i < 30; i++)
        {
            fsm.Step(0.05, monitor, cursor: buttonHeldCursor);
            Assert.False(fsm.IsControllingCursor);
            Assert.Null(fsm.DesiredCursorPosition);
        }

        // Re-center at Idle cleanly and release mouse button -> after ~0.65s stationary, pet grabs cursor with non-null initial target!
        fsm.PlaceAt(420, monitor.WorkArea.Bottom, facingRight: true, monitor);
        for (int i = 0; i < 20 && !fsm.IsControllingCursor; i++)
        {
            fsm.Step(0.05, monitor, cursor: restingCursor);
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.NotNull(fsm.DesiredCursorPosition);

        // Advance several ticks while user mouse stays idle -> DesiredCursorPosition moves progressively rightward.
        double prevTargetX = 448;
        for (int i = 0; i < 8; i++)
        {
            CursorSnapshot followCursor = new(prevTargetX, monitor.WorkArea.Bottom - 45, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            fsm.Step(0.03, monitor, cursor: followCursor);
            Assert.NotNull(fsm.DesiredCursorPosition);
            prevTargetX = fsm.DesiredCursorPosition!.Value.X;
        }

        Assert.True(prevTargetX > 460.0);

        // Simulate user abruptly flicking the mouse away (> 8.5px external delta) -> instant release & startled Fall recoil!
        CursorSnapshot yankedCursor = new(prevTargetX - 35, monitor.WorkArea.Bottom - 60, SpeedPxPerSec: 1800, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 35.0);
        fsm.Step(0.02, monitor, cursor: yankedCursor);

        Assert.False(fsm.IsControllingCursor);
        Assert.Null(fsm.DesiredCursorPosition);
        Assert.Equal(PetState.Fall, fsm.State);
    }

    [Fact]
    public void CursorControl_DistantCursorSprintsWithoutTeleporting_AndPushesLongDistance()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            ActivityFrequency = ActivityFrequency.Relaxed,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.25 });

        // Pet starts on far right while cursor sits steadily far left (~1200px away).
        fsm.PlaceAt(1600, monitor.WorkArea.Bottom, facingRight: false, monitor);
        CursorSnapshot farLeftCursor = new(400, monitor.WorkArea.Bottom - 40, SpeedPxPerSec: 0, IsValid: true);

        // Wait ~1.5s stationary -> pet starts fast sprint approach without jumping instantaneously.
        bool startedSprint = false;
        double prevX = fsm.BottomCenterX;
        for (int i = 0; i < 40; i++)
        {
            fsm.Step(0.05, monitor, cursor: farLeftCursor);
            Assert.True(Math.Abs(fsm.BottomCenterX - prevX) <= 35.0);
            prevX = fsm.BottomCenterX;
            if (fsm.State == PetState.Walk)
            {
                startedSprint = true;
                break;
            }
        }

        Assert.True(startedSprint);

        // Step sprint smoothly until pet reaches the distant cursor (~4s) — verify zero teleport jumps per step.
        for (int i = 0; i < 200 && !fsm.IsControllingCursor; i++)
        {
            fsm.Step(0.03, monitor, cursor: farLeftCursor);
            Assert.True(Math.Abs(fsm.BottomCenterX - prevX) <= 25.0);
            prevX = fsm.BottomCenterX;
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.True(fsm.BottomCenterX <= 460.0);

        // Now keep following cursor through full push/tug run -> total cursor carry spans well beyond 250 DIP (> 7cm).
        double curX = fsm.DesiredCursorPosition!.Value.X;
        double startCurX = curX;
        double maxCarryDelta = 0;
        for (int i = 0; i < 120 && fsm.IsControllingCursor; i++)
        {
            CursorSnapshot follow = new(curX, fsm.DesiredCursorPosition.Value.Y, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            fsm.Step(0.03, monitor, cursor: follow);
            if (fsm.DesiredCursorPosition is (double nx, _))
            {
                curX = nx;
                maxCarryDelta = Math.Max(maxCarryDelta, Math.Abs(curX - startCurX));
            }
        }

        Assert.True(maxCarryDelta >= 260.0);
    }

    [Fact]
    public void CursorControl_HighAltitudeCursorTriggersLeapCatchAndPullsDown()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.25 });

        // Place pet right below a stationary cursor parked high up near top-center (y = 380).
        fsm.PlaceAt(900, monitor.WorkArea.Bottom, facingRight: true, monitor);
        CursorSnapshot highCursor = new(900, 380, SpeedPxPerSec: 0, IsValid: true);

        bool leapedUp = false;
        bool caughtInAir = false;
        double curX = 900;
        double curY = 380;

        for (int i = 0; i < 180; i++)
        {
            CursorSnapshot snap = new(curX, curY, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            fsm.Step(0.025, monitor, cursor: snap);

            if (fsm.State == PetState.Fall && fsm.VelocityY < -500)
            {
                leapedUp = true;
            }

            if (fsm.IsControllingCursor && fsm.DesiredCursorPosition is (double tx, double ty))
            {
                if (fsm.BottomCenterY < monitor.WorkArea.Bottom - 80)
                {
                    caughtInAir = true;
                }
                curX = tx;
                curY = ty;
                if (fsm.BottomCenterY >= monitor.WorkArea.Bottom - 2 && Math.Abs(curX - 900) > 80)
                {
                    break;
                }
            }
        }

        Assert.True(leapedUp);
        Assert.True(caughtInAir);
        Assert.True(curY > 750);
    }

    [Fact]
    public void CursorControl_ShoveSlideGlidesAfterPetStops()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.45 });

        fsm.PlaceAt(300, monitor.WorkArea.Bottom, facingRight: true, monitor);
        CursorSnapshot restingCursor = new(325, monitor.WorkArea.Bottom - 40, SpeedPxPerSec: 0, IsValid: true);

        for (int i = 0; i < 20 && !fsm.IsControllingCursor; i++)
        {
            fsm.Step(0.05, monitor, cursor: restingCursor);
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.Equal(CursorInteractionStyle.ShoveSlide, fsm.ActiveCursorStyle);

        double curX = fsm.DesiredCursorPosition!.Value.X;
        double curY = fsm.DesiredCursorPosition.Value.Y;

        // Advance through windup (0.28s) until the pet shoves off and stands watching in Happy/Action.
        for (int i = 0; i < 20 && fsm.State == PetState.Walk; i++)
        {
            CursorSnapshot follow = new(curX, curY, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            fsm.Step(0.025, monitor, cursor: follow);
            if (fsm.DesiredCursorPosition is (double nx, double ny))
            {
                curX = nx;
                curY = ny;
            }
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.True(fsm.State is PetState.Happy or PetState.Action);
        double petStopX = fsm.BottomCenterX;
        double releaseX = curX;

        // While the pet stands still, the shoved cursor glides independently on momentum across the desktop.
        for (int i = 0; i < 35 && fsm.IsControllingCursor; i++)
        {
            CursorSnapshot follow = new(curX, curY, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            fsm.Step(0.025, monitor, cursor: follow);
            if (fsm.DesiredCursorPosition is (double nx, double ny))
            {
                curX = nx;
                curY = ny;
            }
        }

        Assert.InRange(Math.Abs(fsm.BottomCenterX - petStopX), 0, 1.0);
        Assert.True(curX - releaseX >= 260.0);
    }

    [Fact]
    public void CursorControl_ThrowArcLaunchesParabolicBounceAndCanAbortMidFlight()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.20 });

        fsm.PlaceAt(300, monitor.WorkArea.Bottom, facingRight: true, monitor);
        CursorSnapshot restingCursor = new(325, monitor.WorkArea.Bottom - 40, SpeedPxPerSec: 0, IsValid: true);

        for (int i = 0; i < 20 && !fsm.IsControllingCursor; i++)
        {
            fsm.Step(0.05, monitor, cursor: restingCursor);
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.Equal(CursorInteractionStyle.ThrowArc, fsm.ActiveCursorStyle);

        double curX = fsm.DesiredCursorPosition!.Value.X;
        double curY = fsm.DesiredCursorPosition.Value.Y;

        for (int i = 0; i < 20 && fsm.State == PetState.Walk; i++)
        {
            CursorSnapshot follow = new(curX, curY, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            fsm.Step(0.025, monitor, cursor: follow);
            if (fsm.DesiredCursorPosition is (double nx, double ny))
            {
                curX = nx;
                curY = ny;
            }
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.True(fsm.State is PetState.Happy or PetState.Action);
        double launchStartX = curX;
        double launchStartY = curY;
        double minY = curY;

        for (int i = 0; i < 12 && fsm.IsControllingCursor; i++)
        {
            CursorSnapshot follow = new(curX, curY, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            fsm.Step(0.025, monitor, cursor: follow);
            if (fsm.DesiredCursorPosition is (double nx, double ny))
            {
                curX = nx;
                curY = ny;
                minY = Math.Min(minY, ny);
            }
        }

        Assert.True(minY < launchStartY - 80.0);
        Assert.True(curX > launchStartX + 200.0);

        // User grabbing or moving the mouse mid-flight must cancel immediately and startle the pet.
        CursorSnapshot interceptCursor = new(curX, curY, SpeedPxPerSec: 1500, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 25.0);
        fsm.Step(0.025, monitor, cursor: interceptCursor);

        Assert.False(fsm.IsControllingCursor);
        Assert.Equal(CursorInteractionStyle.None, fsm.ActiveCursorStyle);
        Assert.Null(fsm.DesiredCursorPosition);
        Assert.Equal(PetState.Surprised, fsm.State);
    }

    [Fact]
    public void CursorControl_CarryWalksWithCursorAttached()
    {
        MonitorDescriptor monitor = TestFixtures.PrimaryMonitor1080();
        AppSettings settings = new()
        {
            MovementMode = MovementMode.FreeRoam,
            EnableGravity = true,
            EnableCursorPlay = true,
            EnableCursorControl = true
        };
        PetStateMachine fsm = new(TestFixtures.CreateSampleManifest(), settings, monitor, new FakeRandomSource { FixedDouble = 0.85 });

        fsm.PlaceAt(300, monitor.WorkArea.Bottom, facingRight: true, monitor);
        CursorSnapshot restingCursor = new(325, monitor.WorkArea.Bottom - 40, SpeedPxPerSec: 0, IsValid: true);

        for (int i = 0; i < 20 && !fsm.IsControllingCursor; i++)
        {
            fsm.Step(0.05, monitor, cursor: restingCursor);
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.Equal(CursorInteractionStyle.Carry, fsm.ActiveCursorStyle);

        double curX = fsm.DesiredCursorPosition!.Value.X;
        double curY = fsm.DesiredCursorPosition.Value.Y;

        for (int i = 0; i < 20; i++)
        {
            CursorSnapshot follow = new(curX, curY, SpeedPxPerSec: 0, IsValid: true, AnyButtonDown: false, UserExternalDeltaPx: 0);
            fsm.Step(0.025, monitor, cursor: follow);
            curX = fsm.DesiredCursorPosition!.Value.X;
            curY = fsm.DesiredCursorPosition.Value.Y;
        }

        Assert.True(fsm.IsControllingCursor);
        Assert.Equal(PetState.Walk, fsm.State);
        Assert.InRange(Math.Abs(curX - fsm.BottomCenterX), 0, 100.0);
    }
}
