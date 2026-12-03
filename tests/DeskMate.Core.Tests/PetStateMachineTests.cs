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
}
