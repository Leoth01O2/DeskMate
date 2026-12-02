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

    public void BlitFrame(byte[] pbgraSource, bool flipHorizontal)
    {
        if (_bitsPtr == nint.Zero || Width <= 0 || Height <= 0)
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
