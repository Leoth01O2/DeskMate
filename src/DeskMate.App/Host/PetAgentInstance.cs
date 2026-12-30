using DeskMate.Core.Engine;
using DeskMate.Core.Models;
using DeskMate.Platform.Windows.Rendering;

namespace DeskMate.App.Host;

/// <summary>
/// Represents an active desktop companion instance owning its own simulation state machine
/// and non-activating Win32 sprite/bubble overlays while sharing frame caches with matching siblings.
/// </summary>
internal sealed class PetAgentInstance : IDisposable
{
    private string? _lastRenderedKey;
    private int _lastRenderedX = int.MinValue;
    private int _lastRenderedY = int.MinValue;
    private bool _lastFlip;
    private int _lastRotationBucket;
    private int _lastScaleXBucket = 100;
    private int _lastScaleYBucket = 100;
    private double _lastOpacity = -1;
    private bool _disposed;

    public int SlotIndex { get; set; }
    public bool IsPrimary => SlotIndex == 0;
    public CharacterPackDescriptor Pack { get; set; }
    public PetStateMachine Fsm { get; }
    public MonitorDescriptor ActiveMonitor { get; set; }
    public SpriteFrameCache FrameCache { get; set; }
    public LayeredSpriteWindow SpriteWindow { get; }
    public LayeredBubbleWindow BubbleWindow { get; }

    public double RecentWindowRideBoostSec { get; set; }
    public double DragLastCursorTime { get; set; }
    public bool HiddenByFullscreen { get; set; }

    public double BubbleRemainingSeconds { get; set; }
    public BubblePromptKind ActiveBubblePrompt { get; set; }
    public string? LastQuickReminderLabel { get; set; }
    public int FramesPresentedSinceLastSample { get; set; }

    public PetAgentInstance(
        int slotIndex,
        CharacterPackDescriptor pack,
        PetStateMachine fsm,
        MonitorDescriptor initialMonitor,
        SpriteFrameCache initialCache,
        bool clickThrough)
    {
        SlotIndex = slotIndex;
        Pack = pack;
        Fsm = fsm;
        ActiveMonitor = initialMonitor;
        FrameCache = initialCache;

        SpriteWindow = new LayeredSpriteWindow();
        BubbleWindow = new LayeredBubbleWindow();
        SpriteWindow.SetClickThrough(clickThrough);
    }

    public void InvalidateRenderState() => _lastRenderedKey = null;

    public bool IsBusyOrMoving =>
        Fsm.State is not (PetState.Idle or PetState.Sit or PetState.Sleep) ||
        RecentWindowRideBoostSec > 0 ||
        Fsm.IsAudioVibing ||
        Fsm.IsSpringActive;

    public (int AnchorX, int AnchorTopY) ComputeBubbleAnchor()
    {
        int anchorX = (int)Math.Round(Fsm.BottomCenterX);
        int anchorTopY = (int)Math.Round(Fsm.BottomCenterY - (FrameCache.ScaledHeight * Pack.Manifest.Anchor.Y) + (16 * ActiveMonitor.DpiScale));
        return (anchorX, anchorTopY);
    }

    public void ShowPromptBubble(
        string text,
        BubblePromptKind promptKind,
        double durationSeconds,
        bool darkTheme,
        double opacity,
        string doneLabel = "",
        string snoozeLabel = "")
    {
        if (_disposed || HiddenByFullscreen)
        {
            return;
        }

        bool hasButtons = promptKind != BubblePromptKind.None;
        (int anchorX, int anchorTopY) = ComputeBubbleAnchor();
        BubbleWindow.ShowMessage(
            text,
            anchorX,
            anchorTopY,
            ActiveMonitor,
            darkTheme,
            hasButtons,
            doneLabel,
            snoozeLabel,
            opacity);

        ActiveBubblePrompt = promptKind;
        BubbleRemainingSeconds = durationSeconds;
    }

    public void HideBubble()
    {
        BubbleRemainingSeconds = 0;
        ActiveBubblePrompt = BubblePromptKind.None;
        BubbleWindow.Hide();
    }

    public void TickBubble(double dt)
    {
        if (BubbleRemainingSeconds <= 0)
        {
            return;
        }

        BubbleRemainingSeconds -= dt;
        if (BubbleRemainingSeconds <= 0)
        {
            HideBubble();
        }
    }

    public void SetFullscreenHidden(bool shouldHide)
    {
        if (shouldHide == HiddenByFullscreen)
        {
            return;
        }

        HiddenByFullscreen = shouldHide;
        SpriteWindow.SetVisible(!shouldHide);
        if (shouldHide)
        {
            BubbleWindow.Hide();
        }
        else
        {
            SpriteWindow.EnsureTopmost();
            PresentCurrentPose(force: true, opacity: _lastOpacity > 0 ? _lastOpacity : 1.0);
        }
    }

    public void PresentCurrentPose(bool force, double opacity)
    {
        if (_disposed || HiddenByFullscreen)
        {
            return;
        }

        PetPose pose = Fsm.CurrentPose;
        if (!FrameCache.TryGetTrimmedFrame(pose.SheetPath, pose.FrameRow, pose.FrameColumn, out TrimmedSpriteFrame frame))
        {
            return;
        }

        int frameW = frame.CanvasWidth;
        int frameH = frame.CanvasHeight;
        int left = (int)Math.Round(pose.BottomCenterX - (Pack.Manifest.Anchor.X * frameW));
        int top = (int)Math.Round(pose.BottomCenterY - (Pack.Manifest.Anchor.Y * frameH));
        bool flipX = !pose.FacingRight && Fsm.CurrentClipAllowsFlipX;
        int rotationBucket = Math.Abs(pose.RotationRadians) < 0.004
            ? 0
            : (int)Math.Round(pose.RotationRadians * 180.0 / Math.PI);
        int scaleXBucket = (int)Math.Round(pose.ScaleX * 100.0);
        int scaleYBucket = (int)Math.Round(pose.ScaleY * 100.0);
        string frameKey = $"{pose.SheetPath}:{pose.FrameRow}:{pose.FrameColumn}";

        bool samePixels = !force &&
            string.Equals(frameKey, _lastRenderedKey, StringComparison.Ordinal) &&
            flipX == _lastFlip &&
            rotationBucket == _lastRotationBucket &&
            scaleXBucket == _lastScaleXBucket &&
            scaleYBucket == _lastScaleYBucket &&
            Math.Abs(opacity - _lastOpacity) < 0.005;

        bool moved = left != _lastRenderedX || top != _lastRenderedY;

        if (samePixels && !moved)
        {
            return;
        }

        if (samePixels && moved)
        {
            SpriteWindow.MovePosition(left, top);
        }
        else
        {
            bool smoothSampling = Pack.Manifest.RenderHint != RenderHint.Pixel;
            SpriteWindow.PresentTrimmedFrame(
                in frame,
                left,
                top,
                flipX,
                opacity,
                pose.RotationRadians,
                smoothSampling,
                pose.ScaleX,
                pose.ScaleY,
                Pack.Manifest.Anchor.X,
                Pack.Manifest.Anchor.Y);
            _lastRenderedKey = frameKey;
            _lastFlip = flipX;
            _lastRotationBucket = rotationBucket;
            _lastScaleXBucket = scaleXBucket;
            _lastScaleYBucket = scaleYBucket;
            _lastOpacity = opacity;
        }

        _lastRenderedX = left;
        _lastRenderedY = top;
        FramesPresentedSinceLastSample++;

        if (moved && BubbleRemainingSeconds > 0)
        {
            (int anchorX, int anchorTopY) = ComputeBubbleAnchor();
            BubbleWindow.MoveAnchor(anchorX, anchorTopY, ActiveMonitor);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        BubbleWindow.Dispose();
        SpriteWindow.Dispose();
    }
}

internal enum BubblePromptKind
{
    None = 0,
    BreakReminder = 1,
    QuickReminder = 2,
    PomodoroFocusDone = 3,
    PomodoroBreakDone = 4
}
