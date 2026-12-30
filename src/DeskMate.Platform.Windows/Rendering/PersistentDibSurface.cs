using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DeskMate.Platform.Windows.Native;

namespace DeskMate.Platform.Windows.Rendering;

/// <summary>
/// Manages a persistent 32-bit top-down DIBSection and memory DC for zero-leak UpdateLayeredWindow calls.
/// </summary>
internal sealed unsafe class PersistentDibSurface : IDisposable
{
    private nint _screenDc;
    private nint _memDc;
    private nint _hBitmap;
    private nint _oldBitmap;
    private nint _bitsPtr;
    private bool _disposed;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public nint MemoryDc => _memDc;
    public nint ScreenDc => _screenDc;
    public nint BitsPointer => _bitsPtr;

    public void EnsureSize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        int safeW = Math.Max(1, width);
        int safeH = Math.Max(1, height);
        if (_hBitmap != nint.Zero && Width == safeW && Height == safeH)
        {
            return;
        }

        ReleaseGdiResources();

        _screenDc = Win32Native.GetDC(nint.Zero);
        _memDc = Win32Native.CreateCompatibleDC(_screenDc);

        Win32Native.BITMAPINFO bmi = new()
        {
            bmiHeader = new Win32Native.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
                biWidth = safeW,
                biHeight = -safeH, // Top-down DIB matching byte buffer row order
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Win32Native.BI_RGB
            }
        };

        _hBitmap = Win32Native.CreateDIBSection(
            _screenDc,
            ref bmi,
            Win32Native.DIB_RGB_COLORS,
            out _bitsPtr,
            nint.Zero,
            0);

        if (_hBitmap == nint.Zero || _bitsPtr == nint.Zero)
        {
            ReleaseGdiResources();
            throw new InvalidOperationException($"CreateDIBSection failed for {safeW}x{safeH}.");
        }

        _oldBitmap = Win32Native.SelectObject(_memDc, _hBitmap);
        Width = safeW;
        Height = safeH;
    }

    public void BlitFrame(byte[] pbgraSource, bool flipHorizontal, double rotationRadians = 0.0, bool smoothSampling = true)
    {
        if (pbgraSource is null || _bitsPtr == nint.Zero || Width <= 0 || Height <= 0)
        {
            return;
        }

        int totalPixels = Width * Height;
        if (pbgraSource.Length < totalPixels * 4)
        {
            return;
        }

        fixed (byte* srcBytes = pbgraSource)
        {
            if (!double.IsFinite(rotationRadians) || Math.Abs(rotationRadians) < 0.004)
            {
                if (!flipHorizontal)
                {
                    long byteCount = (long)totalPixels * 4;
                    Buffer.MemoryCopy(srcBytes, (void*)_bitsPtr, byteCount, byteCount);
                }
                else
                {
                    uint* srcPixels = (uint*)srcBytes;
                    uint* dstPixels = (uint*)_bitsPtr;
                    int w = Width;
                    for (int y = 0; y < Height; y++)
                    {
                        uint* srcRow = srcPixels + (y * w);
                        uint* dstRow = dstPixels + (y * w);
                        for (int x = 0; x < w; x++)
                        {
                            dstRow[x] = srcRow[w - 1 - x];
                        }
                    }
                }
                return;
            }

            BlitRotated((uint*)srcBytes, (uint*)_bitsPtr, Width, Height, flipHorizontal, rotationRadians, smoothSampling);
        }
    }

    public void BlitTrimmedFrame(
        in TrimmedSpriteFrame frame,
        bool flipHorizontal,
        double rotationRadians = 0.0,
        bool smoothSampling = true,
        double scaleX = 1.0,
        double scaleY = 1.0,
        double anchorX = 0.5,
        double anchorY = 0.92)
    {
        if (_bitsPtr == nint.Zero || Width <= 0 || Height <= 0)
        {
            return;
        }

        uint totalBytes = checked((uint)(Width * Height * 4));
        Unsafe.InitBlockUnaligned((void*)_bitsPtr, 0, totalBytes);

        if (frame.Width <= 0 || frame.Height <= 0 || frame.Pixels.Length < frame.Width * frame.Height * 4)
        {
            return;
        }

        bool hasRotation = double.IsFinite(rotationRadians) && Math.Abs(rotationRadians) >= 0.004;
        double safeSx = double.IsFinite(scaleX) ? Math.Clamp(scaleX, 0.5, 1.6) : 1.0;
        double safeSy = double.IsFinite(scaleY) ? Math.Clamp(scaleY, 0.5, 1.6) : 1.0;
        bool hasScale = Math.Abs(safeSx - 1.0) >= 0.004 || Math.Abs(safeSy - 1.0) >= 0.004;

        fixed (byte* srcBytes = frame.Pixels)
        {
            if (!hasRotation && !hasScale)
            {
                BlitTrimmedUnscaled(
                    (uint*)srcBytes,
                    (uint*)_bitsPtr,
                    frame.OffsetX,
                    frame.OffsetY,
                    frame.Width,
                    frame.Height,
                    frame.CanvasWidth,
                    Width,
                    Height,
                    flipHorizontal);
                return;
            }

            BlitTrimmedTransformed(
                (uint*)srcBytes,
                (uint*)_bitsPtr,
                in frame,
                Width,
                Height,
                flipHorizontal,
                hasRotation ? rotationRadians : 0.0,
                safeSx,
                safeSy,
                anchorX,
                anchorY,
                smoothSampling);
        }
    }

    private static void BlitTrimmedUnscaled(
        uint* srcPixels,
        uint* dstPixels,
        int offsetX,
        int offsetY,
        int cropW,
        int cropH,
        int canvasW,
        int dstW,
        int dstH,
        bool flipHorizontal)
    {
        int dstStartX = flipHorizontal ? (canvasW - offsetX - cropW) : offsetX;
        int dstStartY = offsetY;

        int srcStartX = dstStartX < 0 ? -dstStartX : 0;
        int srcStartY = dstStartY < 0 ? -dstStartY : 0;
        int copyW = Math.Min(cropW - srcStartX, dstW - Math.Max(0, dstStartX));
        int copyH = Math.Min(cropH - srcStartY, dstH - Math.Max(0, dstStartY));
        if (copyW <= 0 || copyH <= 0)
        {
            return;
        }

        int drawX = Math.Max(0, dstStartX);
        int drawY = Math.Max(0, dstStartY);

        if (!flipHorizontal)
        {
            long rowBytes = (long)copyW * 4;
            for (int y = 0; y < copyH; y++)
            {
                uint* srcRow = srcPixels + ((srcStartY + y) * cropW) + srcStartX;
                uint* dstRow = dstPixels + ((drawY + y) * dstW) + drawX;
                Buffer.MemoryCopy(srcRow, dstRow, rowBytes, rowBytes);
            }
        }
        else
        {
            for (int y = 0; y < copyH; y++)
            {
                uint* srcRow = srcPixels + ((srcStartY + y) * cropW);
                uint* dstRow = dstPixels + ((drawY + y) * dstW) + drawX;
                for (int x = 0; x < copyW; x++)
                {
                    int flippedCol = cropW - 1 - (srcStartX + x);
                    dstRow[x] = srcRow[flippedCol];
                }
            }
        }
    }

    private static void BlitTrimmedTransformed(
        uint* srcPixels,
        uint* dstPixels,
        in TrimmedSpriteFrame frame,
        int dstW,
        int dstH,
        bool flipHorizontal,
        double angleRad,
        double scaleX,
        double scaleY,
        double anchorX,
        double anchorY,
        bool smoothSampling)
    {
        int canvasW = frame.CanvasWidth;
        int canvasH = frame.CanvasHeight;
        int offX = frame.OffsetX;
        int offY = frame.OffsetY;
        int cropW = frame.Width;
        int cropH = frame.Height;

        // Smoothly blend between foot anchor (grounded squash/stretch) and body center (mid-air rotation)
        // so starting or stopping squash/stretch while rotating never teleports the pivot.
        double centerX = (canvasW - 1) * 0.5;
        double centerY = (canvasH - 1) * 0.54;
        double footX = canvasW * Math.Clamp(anchorX, 0.0, 1.0);
        double footY = canvasH * Math.Clamp(anchorY, 0.0, 1.0);
        double rotBlend = Math.Clamp(Math.Abs(angleRad) / 0.15, 0.0, 1.0);
        double pivotX = footX + ((centerX - footX) * rotBlend);
        double pivotY = footY + ((centerY - footY) * rotBlend);

        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);
        double invSx = 1.0 / scaleX;
        double invSy = 1.0 / scaleY;

        for (int y = 0; y < dstH; y++)
        {
            double oy = y - pivotY;
            uint* dstRow = dstPixels + (y * dstW);

            for (int x = 0; x < dstW; x++)
            {
                double ox = x - pivotX;
                double rx = ((ox * cos) + (oy * sin)) * invSx + pivotX;
                double sy = ((-ox * sin) + (oy * cos)) * invSy + pivotY;
                double sx = flipHorizontal ? (canvasW - 1.0 - rx) : rx;

                double cx = sx - offX;
                double cy = sy - offY;
                if (cx < -0.5 || cx > cropW - 0.5 || cy < -0.5 || cy > cropH - 0.5)
                {
                    continue;
                }

                if (!smoothSampling)
                {
                    int ix = Math.Clamp((int)Math.Round(cx), 0, cropW - 1);
                    int iy = Math.Clamp((int)Math.Round(cy), 0, cropH - 1);
                    dstRow[x] = srcPixels[(iy * cropW) + ix];
                    continue;
                }

                int x0 = (int)Math.Floor(cx);
                int y0 = (int)Math.Floor(cy);
                int x1 = x0 + 1;
                int y1 = y0 + 1;

                double fx = cx - x0;
                double fy = cy - y0;
                double w00 = (1.0 - fx) * (1.0 - fy);
                double w10 = fx * (1.0 - fy);
                double w01 = (1.0 - fx) * fy;
                double w11 = fx * fy;

                uint p00 = ((uint)x0 < (uint)cropW && (uint)y0 < (uint)cropH) ? srcPixels[(y0 * cropW) + x0] : 0u;
                uint p10 = ((uint)x1 < (uint)cropW && (uint)y0 < (uint)cropH) ? srcPixels[(y0 * cropW) + x1] : 0u;
                uint p01 = ((uint)x0 < (uint)cropW && (uint)y1 < (uint)cropH) ? srcPixels[(y1 * cropW) + x0] : 0u;
                uint p11 = ((uint)x1 < (uint)cropW && (uint)y1 < (uint)cropH) ? srcPixels[(y1 * cropW) + x1] : 0u;

                if ((p00 | p10 | p01 | p11) == 0u)
                {
                    continue;
                }

                double b = ((p00 & 0xFF) * w00) + ((p10 & 0xFF) * w10) + ((p01 & 0xFF) * w01) + ((p11 & 0xFF) * w11);
                double g = (((p00 >> 8) & 0xFF) * w00) + (((p10 >> 8) & 0xFF) * w10) + (((p01 >> 8) & 0xFF) * w01) + (((p11 >> 8) & 0xFF) * w11);
                double r = (((p00 >> 16) & 0xFF) * w00) + (((p10 >> 16) & 0xFF) * w10) + (((p01 >> 16) & 0xFF) * w01) + (((p11 >> 16) & 0xFF) * w11);
                double a = (((p00 >> 24) & 0xFF) * w00) + (((p10 >> 24) & 0xFF) * w10) + (((p01 >> 24) & 0xFF) * w01) + (((p11 >> 24) & 0xFF) * w11);

                uint ib = (uint)Math.Clamp((int)(b + 0.5), 0, 255);
                uint ig = (uint)Math.Clamp((int)(g + 0.5), 0, 255);
                uint ir = (uint)Math.Clamp((int)(r + 0.5), 0, 255);
                uint ia = (uint)Math.Clamp((int)(a + 0.5), 0, 255);

                dstRow[x] = ib | (ig << 8) | (ir << 16) | (ia << 24);
            }
        }
    }

    private static void BlitRotated(
        uint* srcPixels,
        uint* dstPixels,
        int w,
        int h,
        bool flipHorizontal,
        double angleRad,
        bool smoothSampling)
    {
        double cx = (w - 1) * 0.5;
        double cy = (h - 1) * 0.54;
        double cos = Math.Cos(angleRad);
        double sin = Math.Sin(angleRad);

        for (int y = 0; y < h; y++)
        {
            double oy = y - cy;
            uint* dstRow = dstPixels + (y * w);

            for (int x = 0; x < w; x++)
            {
                double ox = x - cx;
                double rx = (ox * cos) + (oy * sin) + cx;
                double sy = (-ox * sin) + (oy * cos) + cy;
                double sx = flipHorizontal ? (w - 1.0 - rx) : rx;

                if (sx < -0.5 || sx > w - 0.5 || sy < -0.5 || sy > h - 0.5)
                {
                    dstRow[x] = 0;
                    continue;
                }

                if (!smoothSampling)
                {
                    int ix = Math.Clamp((int)Math.Round(sx), 0, w - 1);
                    int iy = Math.Clamp((int)Math.Round(sy), 0, h - 1);
                    dstRow[x] = srcPixels[(iy * w) + ix];
                    continue;
                }

                int x0 = (int)Math.Floor(sx);
                int y0 = (int)Math.Floor(sy);
                int x1 = x0 + 1;
                int y1 = y0 + 1;

                double fx = sx - x0;
                double fy = sy - y0;
                double w00 = (1.0 - fx) * (1.0 - fy);
                double w10 = fx * (1.0 - fy);
                double w01 = (1.0 - fx) * fy;
                double w11 = fx * fy;

                uint p00 = ((uint)x0 < (uint)w && (uint)y0 < (uint)h) ? srcPixels[(y0 * w) + x0] : 0u;
                uint p10 = ((uint)x1 < (uint)w && (uint)y0 < (uint)h) ? srcPixels[(y0 * w) + x1] : 0u;
                uint p01 = ((uint)x0 < (uint)w && (uint)y1 < (uint)h) ? srcPixels[(y1 * w) + x0] : 0u;
                uint p11 = ((uint)x1 < (uint)w && (uint)y1 < (uint)h) ? srcPixels[(y1 * w) + x1] : 0u;

                if ((p00 | p10 | p01 | p11) == 0u)
                {
                    dstRow[x] = 0;
                    continue;
                }

                double b = ((p00 & 0xFF) * w00) + ((p10 & 0xFF) * w10) + ((p01 & 0xFF) * w01) + ((p11 & 0xFF) * w11);
                double g = (((p00 >> 8) & 0xFF) * w00) + (((p10 >> 8) & 0xFF) * w10) + (((p01 >> 8) & 0xFF) * w01) + (((p11 >> 8) & 0xFF) * w11);
                double r = (((p00 >> 16) & 0xFF) * w00) + (((p10 >> 16) & 0xFF) * w10) + (((p01 >> 16) & 0xFF) * w01) + (((p11 >> 16) & 0xFF) * w11);
                double a = (((p00 >> 24) & 0xFF) * w00) + (((p10 >> 24) & 0xFF) * w10) + (((p01 >> 24) & 0xFF) * w01) + (((p11 >> 24) & 0xFF) * w11);

                uint ib = (uint)Math.Clamp((int)(b + 0.5), 0, 255);
                uint ig = (uint)Math.Clamp((int)(g + 0.5), 0, 255);
                uint ir = (uint)Math.Clamp((int)(r + 0.5), 0, 255);
                uint ia = (uint)Math.Clamp((int)(a + 0.5), 0, 255);

                dstRow[x] = ib | (ig << 8) | (ir << 16) | (ia << 24);
            }
        }
    }

    private void ReleaseGdiResources()
    {
        if (_memDc != nint.Zero && _oldBitmap != nint.Zero)
        {
            Win32Native.SelectObject(_memDc, _oldBitmap);
            _oldBitmap = nint.Zero;
        }

        if (_hBitmap != nint.Zero)
        {
            Win32Native.DeleteObject(_hBitmap);
            _hBitmap = nint.Zero;
            _bitsPtr = nint.Zero;
        }

        if (_memDc != nint.Zero)
        {
            Win32Native.DeleteDC(_memDc);
            _memDc = nint.Zero;
        }

        if (_screenDc != nint.Zero)
        {
            Win32Native.ReleaseDC(nint.Zero, _screenDc);
            _screenDc = nint.Zero;
        }

        Width = 0;
        Height = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        ReleaseGdiResources();
        _disposed = true;
    }
}
