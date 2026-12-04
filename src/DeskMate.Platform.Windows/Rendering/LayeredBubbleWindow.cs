using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using DeskMate.Core.Models;
using DeskMate.Platform.Windows.Native;

namespace DeskMate.Platform.Windows.Rendering;

/// <summary>
/// Non-activating layered speech bubble supporting adaptive dark/light styling and break-reminder pill buttons.
/// </summary>
public sealed unsafe class LayeredBubbleWindow : IDisposable
{
    private static readonly string WindowClassName = "DeskMateSpeechBubbleWindow";
    private static bool _classRegistered;
    private static WndProcDelegate? _staticWndProcRef;
    private static readonly Dictionary<nint, LayeredBubbleWindow> InstancesByHwnd = [];

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly PersistentDibSurface _surface = new();
    private nint _hwnd;
    private bool _visible;
    private bool _isBreakPrompt;
    private int _totalW;
    private int _totalH;
    private int _shadowPad;
    private int _lastLeft = int.MinValue;
    private int _lastTop = int.MinValue;
    private Rectangle _doneButtonRect;
    private Rectangle _snoozeButtonRect;
    private Rectangle _bubbleBodyRect;
    private bool _disposed;

    /// <summary>Fired when the user clicks "Done" on a break reminder bubble.</summary>
    public event Action? BreakDoneClicked;

    /// <summary>Fired when the user clicks "Snooze 5m" on a break reminder bubble.</summary>
    public event Action? BreakSnoozeClicked;

    /// <summary>Fired when the user clicks a normal speech bubble to dismiss it.</summary>
    public event Action? Dismissed;

    /// <summary>Initializes the layered speech bubble window.</summary>
    public LayeredBubbleWindow()
    {
        EnsureClassRegistered();

        int exStyle = Win32Native.WS_EX_LAYERED
                    | Win32Native.WS_EX_TOPMOST
                    | Win32Native.WS_EX_TOOLWINDOW
                    | Win32Native.WS_EX_NOACTIVATE;

        _hwnd = Win32Native.CreateWindowExW(
            exStyle,
            WindowClassName,
            "DeskMate Bubble",
            Win32Native.WS_POPUP,
            0,
            0,
            1,
            1,
            nint.Zero,
            nint.Zero,
            Win32Native.GetModuleHandleW(null),
            nint.Zero);

        if (_hwnd == nint.Zero)
        {
            throw new InvalidOperationException($"Failed to create bubble window: {Marshal.GetLastWin32Error()}");
        }

        InstancesByHwnd[_hwnd] = this;
    }

    /// <summary>Shows or updates the speech bubble anchored cleanly above the pet.</summary>
    public void ShowMessage(
        string text,
        int anchorScreenX,
        int anchorScreenTopY,
        MonitorDescriptor monitor,
        bool darkTheme,
        bool isBreakReminder,
        string doneLabel,
        string snoozeLabel,
        double opacity = 1.0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hwnd == nint.Zero || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _isBreakPrompt = isBreakReminder;
        double dpi = Math.Max(1.0, monitor.DpiScale);

        int maxBubbleW = (int)Math.Round(330 * dpi);
        int paddingX = (int)Math.Round(16 * dpi);
        int paddingY = (int)Math.Round(11 * dpi);
        int tailH = (int)Math.Round(10 * dpi);
        int shadowPad = (int)Math.Round(10 * dpi);
        int btnH = isBreakReminder ? (int)Math.Round(32 * dpi) : 0;
        int btnGapTop = isBreakReminder ? (int)Math.Round(12 * dpi) : 0;

        using Font font = new("Segoe UI", 14.5f * (float)dpi, FontStyle.Regular, GraphicsUnit.Pixel);
        using Font btnFont = new("Segoe UI", 13.0f * (float)dpi, FontStyle.Bold, GraphicsUnit.Pixel);

        Size textSize;
        using (Bitmap measureBmp = new(1, 1))
        using (Graphics mg = Graphics.FromImage(measureBmp))
        {
            mg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            SizeF measured = mg.MeasureString(text, font, maxBubbleW - (paddingX * 2));
            textSize = new Size((int)Math.Ceiling(measured.Width) + 4, (int)Math.Ceiling(measured.Height) + 2);
        }

        int minWidthForButtons = isBreakReminder ? (int)Math.Round(240 * dpi) : 0;
        int bubbleW = Math.Max(Math.Max(textSize.Width + (paddingX * 2), minWidthForButtons), (int)Math.Round(125 * dpi));
        int bubbleH = textSize.Height + (paddingY * 2) + btnGapTop + btnH;

        int totalW = bubbleW + (shadowPad * 2);
        int totalH = bubbleH + tailH + (shadowPad * 2);
        _totalW = totalW;
        _totalH = totalH;
        _shadowPad = shadowPad;

        (int screenLeft, int screenTop) = ComputeAnchoredOrigin(anchorScreenX, anchorScreenTopY, monitor, totalW, totalH, shadowPad);
        _lastLeft = screenLeft;
        _lastTop = screenTop;

        int tailCenterX = Math.Clamp(anchorScreenX - screenLeft, shadowPad + (int)(18 * dpi), totalW - shadowPad - (int)(18 * dpi));

        _bubbleBodyRect = new Rectangle(shadowPad, shadowPad, bubbleW, bubbleH);
        _doneButtonRect = Rectangle.Empty;
        _snoozeButtonRect = Rectangle.Empty;

        using Bitmap bmp = new(totalW, totalH, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            int radius = (int)Math.Round(16 * dpi);
            using GraphicsPath shadowPath = CreateBubblePath(_bubbleBodyRect, radius, tailCenterX, tailH, offsetY: (int)Math.Round(3 * dpi));
            using (SolidBrush shadowBrush = new(Color.FromArgb(52, 0, 0, 0)))
            {
                g.FillPath(shadowBrush, shadowPath);
            }

            using GraphicsPath bodyPath = CreateBubblePath(_bubbleBodyRect, radius, tailCenterX, tailH, offsetY: 0);
            Color bgTop = darkTheme ? Color.FromArgb(234, 34, 42, 60) : Color.FromArgb(238, 255, 255, 255);
            Color bgBottom = darkTheme ? Color.FromArgb(228, 20, 25, 36) : Color.FromArgb(230, 238, 246, 255);
            Color specularTop = darkTheme ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(225, 255, 255, 255);
            Color specularBottom = darkTheme ? Color.FromArgb(46, 130, 175, 245) : Color.FromArgb(135, 168, 194, 230);
            Color fg = darkTheme ? Color.FromArgb(248, 250, 254) : Color.FromArgb(15, 23, 42);

            using (LinearGradientBrush bgBrush = new(
                new Point(_bubbleBodyRect.Left, _bubbleBodyRect.Top),
                new Point(_bubbleBodyRect.Right, _bubbleBodyRect.Bottom + tailH),
                bgTop,
                bgBottom))
            {
                g.FillPath(bgBrush, bodyPath);
            }
            using (LinearGradientBrush borderGrad = new(
                new Point(_bubbleBodyRect.Left, _bubbleBodyRect.Top),
                new Point(_bubbleBodyRect.Right, _bubbleBodyRect.Bottom + tailH),
                specularTop,
                specularBottom))
            using (Pen borderPen = new(borderGrad, Math.Max(1.3f, 1.4f * (float)dpi)))
            {
                g.DrawPath(borderPen, bodyPath);
            }

            RectangleF textRect = new(
                _bubbleBodyRect.Left + paddingX,
                _bubbleBodyRect.Top + paddingY,
                bubbleW - (paddingX * 2),
                textSize.Height + 2);
            using (SolidBrush textBrush = new(fg))
            {
                g.DrawString(text, font, textBrush, textRect);
            }

            if (isBreakReminder)
            {
                int btnY = _bubbleBodyRect.Bottom - paddingY - btnH;
                int halfGap = (int)Math.Round(8 * dpi);
                int availW = bubbleW - (paddingX * 2) - halfGap;
                int btnW = availW / 2;
                int pillRadius = btnH / 2;

                _doneButtonRect = new Rectangle(_bubbleBodyRect.Left + paddingX, btnY, btnW, btnH);
                _snoozeButtonRect = new Rectangle(_doneButtonRect.Right + halfGap, btnY, btnW, btnH);

                DrawPillButton(g, _doneButtonRect, doneLabel, btnFont, Color.FromArgb(0, 122, 255), Color.White, pillRadius);
                Color snoozeBg = darkTheme ? Color.FromArgb(205, 52, 62, 82) : Color.FromArgb(220, 232, 240, 252);
                DrawPillButton(g, _snoozeButtonRect, snoozeLabel, btnFont, snoozeBg, fg, pillRadius);
            }
        }

        byte[] pbgra = CopyPremultipliedBytes(bmp);
        _surface.EnsureSize(totalW, totalH);
        _surface.BlitFrame(pbgra, flipHorizontal: false);

        if (!_visible)
        {
            _visible = true;
            Win32Native.ShowWindow(_hwnd, Win32Native.SW_SHOWNOACTIVATE);
        }

        Win32Native.POINT ptDst = new() { X = screenLeft, Y = screenTop };
        Win32Native.SIZE sz = new() { Width = totalW, Height = totalH };
        Win32Native.POINT ptSrc = new() { X = 0, Y = 0 };
        Win32Native.BLENDFUNCTION blend = new()
        {
            BlendOp = Win32Native.AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = (byte)Math.Clamp((int)Math.Round(opacity * 255.0), 1, 255),
            AlphaFormat = Win32Native.AC_SRC_ALPHA
        };

        Win32Native.UpdateLayeredWindow(
            _hwnd,
            _surface.ScreenDc,
            ref ptDst,
            ref sz,
            _surface.MemoryDc,
            ref ptSrc,
            0,
            ref blend,
            Win32Native.ULW_ALPHA);
    }

    /// <summary>Moves an already visible speech bubble smoothly to track the pet without redrawing pixels.</summary>
    public void MoveAnchor(int anchorScreenX, int anchorScreenTopY, MonitorDescriptor monitor)
    {
        if (_hwnd == nint.Zero || !_visible || _totalW <= 0 || _totalH <= 0)
        {
            return;
        }

        (int screenLeft, int screenTop) = ComputeAnchoredOrigin(anchorScreenX, anchorScreenTopY, monitor, _totalW, _totalH, _shadowPad);
        if (screenLeft == _lastLeft && screenTop == _lastTop)
        {
            return;
        }

        _lastLeft = screenLeft;
        _lastTop = screenTop;
        Win32Native.SetWindowPos(
            _hwnd,
            Win32Native.HWND_TOPMOST,
            screenLeft,
            screenTop,
            0,
            0,
            Win32Native.SWP_NOSIZE | Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE);
    }

    /// <summary>Hides the speech bubble.</summary>
    public void Hide()
    {
        if (_hwnd != nint.Zero && _visible)
        {
            _visible = false;
            Win32Native.ShowWindow(_hwnd, Win32Native.SW_HIDE);
        }
    }

    /// <summary>Re-asserts HWND_TOPMOST status for the visible bubble without activating.</summary>
    public void EnsureTopmost()
    {
        if (_hwnd == nint.Zero || !_visible)
        {
            return;
        }

        Win32Native.SetWindowPos(
            _hwnd,
            Win32Native.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOACTIVATE);
    }

    private static (int ScreenLeft, int ScreenTop) ComputeAnchoredOrigin(
        int anchorScreenX,
        int anchorScreenTopY,
        MonitorDescriptor monitor,
        int totalW,
        int totalH,
        int shadowPad)
    {
        int desiredLeft = anchorScreenX - (totalW / 2);
        int desiredTop = anchorScreenTopY - totalH + shadowPad;

        int minLeft = monitor.WorkArea.Left + 6;
        int maxLeft = Math.Max(minLeft, monitor.WorkArea.Right - totalW - 6);
        int screenLeft = Math.Clamp(desiredLeft, minLeft, maxLeft);

        int minTop = monitor.WorkArea.Top + 6;
        int screenTop = Math.Max(minTop, desiredTop);
        return (screenLeft, screenTop);
    }

    private nint HandleMessage(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Win32Native.WM_LBUTTONUP)
        {
            int x = (short)(lParam.ToInt64() & 0xFFFF);
            int y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);

            if (_isBreakPrompt)
            {
                if (_doneButtonRect.Contains(x, y))
                {
                    Hide();
                    BreakDoneClicked?.Invoke();
                    return nint.Zero;
                }

                if (_snoozeButtonRect.Contains(x, y))
                {
                    Hide();
                    BreakSnoozeClicked?.Invoke();
                    return nint.Zero;
                }
            }
            else if (_bubbleBodyRect.Contains(x, y))
            {
                Hide();
                Dismissed?.Invoke();
                return nint.Zero;
            }
        }
        else if (msg == Win32Native.WM_DESTROY)
        {
            InstancesByHwnd.Remove(hWnd);
            return nint.Zero;
        }

        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static void DrawPillButton(Graphics g, Rectangle rect, string label, Font font, Color fill, Color textColor, int radius)
    {
        using GraphicsPath path = CreateRoundedRect(rect, radius);
        using SolidBrush bg = new(fill);
        g.FillPath(bg, path);

        using StringFormat sf = new()
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter
        };
        using SolidBrush fg = new(textColor);
        g.DrawString(label, font, fg, rect, sf);
    }

    private static GraphicsPath CreateBubblePath(Rectangle body, int radius, int tailCenterX, int tailH, int offsetY)
    {
        Rectangle r = new(body.X, body.Y + offsetY, body.Width, body.Height);
        int d = radius * 2;
        int tailHalfW = Math.Max(6, tailH - 2);
        int tx = Math.Clamp(tailCenterX, r.Left + radius + tailHalfW, r.Right - radius - tailHalfW);

        GraphicsPath path = new();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddLine(r.Right - radius, r.Bottom, tx + tailHalfW, r.Bottom);
        path.AddLine(tx + tailHalfW, r.Bottom, tx, r.Bottom + tailH);
        path.AddLine(tx, r.Bottom + tailH, tx - tailHalfW, r.Bottom);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath CreateRoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        GraphicsPath path = new();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static byte[] CopyPremultipliedBytes(Bitmap bmp)
    {
        byte[] result = new byte[bmp.Width * bmp.Height * 4];
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            int rowBytes = bmp.Width * 4;
            for (int y = 0; y < bmp.Height; y++)
            {
                byte* src = (byte*)data.Scan0 + (y * data.Stride);
                fixed (byte* dst = &result[y * rowBytes])
                {
                    Buffer.MemoryCopy(src, dst, rowBytes, rowBytes);
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        return result;
    }

    private static void EnsureClassRegistered()
    {
        if (_classRegistered)
        {
            return;
        }

        _staticWndProcRef = StaticWndProc;
        nint procPtr = Marshal.GetFunctionPointerForDelegate(_staticWndProcRef);

        fixed (char* clsPtr = WindowClassName)
        {
            Win32Native.WNDCLASSEXW wndClass = new()
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEXW>(),
                lpfnWndProc = procPtr,
                hInstance = Win32Native.GetModuleHandleW(null),
                hCursor = Win32Native.LoadCursorW(nint.Zero, Win32Native.IDC_ARROW),
                lpszClassName = clsPtr
            };

            if (Win32Native.RegisterClassExW(ref wndClass) == 0)
            {
                throw new InvalidOperationException($"RegisterClassExW failed: {Marshal.GetLastWin32Error()}");
            }
        }

        _classRegistered = true;
    }

    private static nint StaticWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (InstancesByHwnd.TryGetValue(hWnd, out LayeredBubbleWindow? instance))
        {
            return instance.HandleMessage(hWnd, msg, wParam, lParam);
        }

        return Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_hwnd != nint.Zero)
        {
            InstancesByHwnd.Remove(_hwnd);
            Win32Native.DestroyWindow(_hwnd);
            _hwnd = nint.Zero;
        }

        _surface.Dispose();
    }
}
