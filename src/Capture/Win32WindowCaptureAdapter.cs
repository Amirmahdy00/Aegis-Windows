using System.Runtime.InteropServices;
using Aegis.SharedContracts;

namespace Aegis.Capture;

/// <summary>
/// Per-HWND Windows capture adapter using PrintWindow strictly on a single verified target window.
/// Invariants:
/// - NO GetDesktopWindow()
/// - NO whole-desktop BitBlt fallback
/// - NO frame persistence to disk
/// - Reports NotInspectable* cleanly for missing, hidden, minimized, zero-size, or non-Windows surfaces.
/// </summary>
public sealed class Win32WindowCaptureAdapter : IWindowCaptureAdapter
{
    private const uint PwRenderFullContent = 0x00000002;
    private const uint DibRgbColors = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hbmp,
        uint uStartScan,
        uint cScanLines,
        [Out] byte[] lpvBits,
        ref BITMAPINFO lpbi,
        uint uUsage);

    private readonly IWindowDiscovery _windowDiscovery;
    private long _sequence;

    public bool AllowWholeDesktopFallback => false;
    public bool IsStopped { get; private set; }

    public Win32WindowCaptureAdapter(IWindowDiscovery? windowDiscovery = null)
    {
        _windowDiscovery = windowDiscovery ?? new Win32WindowDiscovery();
    }

    public async Task<CaptureResult> CaptureTargetWindowAsync(ProcessInstanceId targetInstance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targetInstance);
        cancellationToken.ThrowIfCancellationRequested();
        IsStopped = false;

        if (!OperatingSystem.IsWindows())
        {
            return new CaptureResult(
                CaptureSurfaceState.NotInspectableUnavailable,
                null,
                "capture_requires_windows_os");
        }

        var windows = _windowDiscovery.EnumerateWindowsForProcess(targetInstance.ProcessId);
        var eligible = windows
            .Where(w => w.IsVisible && !w.IsMinimized && ((w.Width == 0 && w.Height == 0) || (w.Width >= 100 && w.Height >= 100)))
            .OrderByDescending(w => w.Area)
            .ToList();

        if (eligible.Count == 0)
        {
            return new CaptureResult(
                windows.Count == 0 ? CaptureSurfaceState.NotInspectableUnavailable : CaptureSurfaceState.NotInspectableMinimized,
                null,
                windows.Count == 0 ? "not_inspectable_no_window" : "not_inspectable_minimized_or_hidden");
        }

        CaptureResult? lastFailure = null;
        foreach (var candidate in eligible)
        {
            var result = await CaptureWindowHandleAsync(targetInstance, candidate.Handle, cancellationToken)
                .ConfigureAwait(false);
            if (result.SurfaceState == CaptureSurfaceState.Inspectable && result.Frame is not null)
                return result;

            lastFailure = result;
        }

        return lastFailure ?? new CaptureResult(
            CaptureSurfaceState.NotInspectableMinimized,
            null,
            "not_inspectable_minimized_or_hidden");
    }

    public Task<CaptureResult> CaptureWindowHandleAsync(ProcessInstanceId targetInstance, IntPtr hWnd, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targetInstance);
        cancellationToken.ThrowIfCancellationRequested();
        IsStopped = false;

        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new CaptureResult(
                CaptureSurfaceState.NotInspectableUnavailable,
                null,
                "capture_requires_windows_os"));
        }

        if (hWnd == IntPtr.Zero)
        {
            return Task.FromResult(new CaptureResult(
                CaptureSurfaceState.NotInspectableUnavailable,
                null,
                "window_handle_invalid"));
        }

        // Strict target-PID ownership check: never capture an unrelated window or desktop.
        GetWindowThreadProcessId(hWnd, out var ownerPid);
        if (ownerPid != (uint)targetInstance.ProcessId)
        {
            return Task.FromResult(new CaptureResult(
                CaptureSurfaceState.NotInspectableUnavailable,
                null,
                "window_owner_pid_mismatch"));
        }

        if (!IsWindowVisible(hWnd) || IsIconic(hWnd))
        {
            return Task.FromResult(new CaptureResult(
                CaptureSurfaceState.NotInspectableMinimized,
                null,
                "window_state_changed_not_inspectable"));
        }

        if (!GetWindowRect(hWnd, out var rect))
        {
            return Task.FromResult(new CaptureResult(
                CaptureSurfaceState.NotInspectableUnavailable,
                null,
                "get_window_rect_failed"));
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return Task.FromResult(new CaptureResult(
                CaptureSurfaceState.NotInspectableUnavailable,
                null,
                "window_zero_size"));
        }

        IntPtr windowDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            windowDc = GetWindowDC(hWnd);
            if (windowDc == IntPtr.Zero)
                return Task.FromResult(new CaptureResult(CaptureSurfaceState.NotInspectableUnavailable, null, "get_window_dc_failed"));

            memDc = CreateCompatibleDC(windowDc);
            if (memDc == IntPtr.Zero)
                return Task.FromResult(new CaptureResult(CaptureSurfaceState.NotInspectableUnavailable, null, "create_compatible_dc_failed"));

            bitmap = CreateCompatibleBitmap(windowDc, width, height);
            if (bitmap == IntPtr.Zero)
                return Task.FromResult(new CaptureResult(CaptureSurfaceState.NotInspectableUnavailable, null, "create_compatible_bitmap_failed"));

            oldBitmap = SelectObject(memDc, bitmap);
            // Try PW_RENDERFULLCONTENT first (best for DWM/hardware-accelerated windows),
            // then fall back strictly on the SAME target hWnd with flags=0 (never desktop capture).
            var printOk = PrintWindow(hWnd, memDc, PwRenderFullContent) || PrintWindow(hWnd, memDc, 0);
            if (!printOk)
            {
                return Task.FromResult(new CaptureResult(CaptureSurfaceState.NotInspectableProtected, null, "print_window_failed_or_protected"));
            }

            var buffer = new byte[checked(width * height * 4)];
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // Top-down BGRA32 (matches ImagePreprocessor isBgra=true)
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0, // BI_RGB
                    biSizeImage = (uint)buffer.Length
                }
            };

            var scanLines = GetDIBits(memDc, bitmap, 0, (uint)height, buffer, ref bmi, DibRgbColors);
            if (scanLines != height)
            {
                Array.Clear(buffer, 0, buffer.Length);
                return Task.FromResult(new CaptureResult(CaptureSurfaceState.NotInspectableUnavailable, null, $"get_dibits_incomplete_{scanLines}_of_{height}"));
            }

            var seq = Interlocked.Increment(ref _sequence);
            var metadata = new FrameMetadata(
                Guid.NewGuid(),
                seq,
                targetInstance,
                DateTimeOffset.UtcNow,
                width,
                height,
                CaptureSurfaceState.Inspectable);

            return Task.FromResult(new CaptureResult(
                CaptureSurfaceState.Inspectable,
                new CapturedFrame(metadata, buffer),
                "captured_hwnd_in_memory"));
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                SelectObject(memDc, oldBitmap);
            if (bitmap != IntPtr.Zero)
                DeleteObject(bitmap);
            if (memDc != IntPtr.Zero)
                DeleteDC(memDc);
            if (windowDc != IntPtr.Zero)
                ReleaseDC(hWnd, windowDc);
        }
    }

    public void Stop()
    {
        IsStopped = true;
    }
}
