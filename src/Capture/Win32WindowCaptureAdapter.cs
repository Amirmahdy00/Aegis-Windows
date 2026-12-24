using System.Globalization;
using System.Runtime.InteropServices;
using Aegis.SharedContracts;

namespace Aegis.Capture;

/// <summary>
/// Strictly numeric, non-sensitive signal statistics for an in-memory captured frame.
/// Contains NO pixels, thumbnails, titles, or frame data.
/// </summary>
public sealed record FrameSignalStats(
    double MeanLuma,
    double MinLuma,
    double MaxLuma,
    double NonBlackFraction,
    bool IsBlankOrUniform);

/// <summary>
/// Per-HWND Windows capture adapter using PrintWindow strictly on a single verified target window.
/// Invariants:
/// - NO GetDesktopWindow()
/// - NO whole-desktop BitBlt fallback
/// - NO frame persistence to disk
/// - Detects blank/black/uniform frames and fails closed with compact numeric diagnostics.
/// </summary>
public sealed class Win32WindowCaptureAdapter : IWindowCaptureAdapter
{
    public const int SignatureGridSize = 16;
    public const int SignatureLength = SignatureGridSize * SignatureGridSize;
    public const double DefaultUnchangedMaxMad = 2.0;
    public const int DefaultUnchangedMaxDiff = 10;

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

    /// <summary>
    /// Computes a tiny 16x16 sampled grayscale byte signature strictly in memory.
    /// Used only to skip redundant ONNX inference for unchanged frames and never persisted to disk.
    /// </summary>
    public static byte[] ComputeGrayscaleSignature(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        var signature = new byte[SignatureLength];
        if (width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return signature;

        for (var gy = 0; gy < SignatureGridSize; gy++)
        {
            var srcY = (int)(((gy + 0.5) * height) / SignatureGridSize);
            if (srcY >= height) srcY = height - 1;
            var rowOffset = srcY * width * 4;

            for (var gx = 0; gx < SignatureGridSize; gx++)
            {
                var srcX = (int)(((gx + 0.5) * width) / SignatureGridSize);
                if (srcX >= width) srcX = width - 1;

                var idx = rowOffset + srcX * 4;
                var b = bgraPixels[idx];
                var g = bgraPixels[idx + 1];
                var r = bgraPixels[idx + 2];
                var luma = (int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b);
                signature[gy * SignatureGridSize + gx] = (byte)Math.Clamp(luma, 0, 255);
            }
        }

        return signature;
    }

    /// <summary>
    /// Returns true if two 16x16 grayscale signatures are close enough to skip redundant ONNX inference
    /// (mean absolute diff &lt; maxMeanAbsDiff and max single-sample diff &lt; maxSingleDiff).
    /// </summary>
    public static bool IsFrameUnchanged(
        ReadOnlySpan<byte> previous,
        ReadOnlySpan<byte> current,
        double maxMeanAbsDiff = DefaultUnchangedMaxMad,
        int maxSingleDiff = DefaultUnchangedMaxDiff)
    {
        if (previous.Length == 0 || previous.Length != current.Length)
            return false;

        long sumAbsDiff = 0;
        var maxDiff = 0;
        for (var i = 0; i < previous.Length; i++)
        {
            var diff = Math.Abs(previous[i] - current[i]);
            sumAbsDiff += diff;
            if (diff > maxDiff) maxDiff = diff;
        }

        var meanAbsDiff = (double)sumAbsDiff / previous.Length;
        return meanAbsDiff < maxMeanAbsDiff && maxDiff < maxSingleDiff;
    }

    /// <summary>
    /// Fast zero-allocation sampled analysis of a top-down BGRA32 buffer to detect blank,
    /// all-black, or solid uniform frames (e.g. hardware-accelerated Qt/DirectComposition failures).
    /// </summary>
    public static FrameSignalStats AnalyzeBgraBuffer(ReadOnlySpan<byte> bgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return new FrameSignalStats(0.0, 0.0, 0.0, 0.0, IsBlankOrUniform: true);

        const int targetGrid = 64;
        var stepX = Math.Max(1, width / targetGrid);
        var stepY = Math.Max(1, height / targetGrid);

        var count = 0L;
        var nonBlack = 0L;
        var sumLuma = 0.0;
        var minLuma = 255.0;
        var maxLuma = 0.0;

        for (var y = 0; y < height; y += stepY)
        {
            var rowOffset = y * width * 4;
            for (var x = 0; x < width; x += stepX)
            {
                var idx = rowOffset + x * 4;
                var b = bgraPixels[idx];
                var g = bgraPixels[idx + 1];
                var r = bgraPixels[idx + 2];
                var luma = 0.299 * r + 0.587 * g + 0.114 * b;

                sumLuma += luma;
                if (luma < minLuma) minLuma = luma;
                if (luma > maxLuma) maxLuma = luma;
                if (luma > 8.0) nonBlack++;
                count++;
            }
        }

        if (count == 0)
            return new FrameSignalStats(0.0, 0.0, 0.0, 0.0, IsBlankOrUniform: true);

        var meanLuma = sumLuma / count;
        var nonBlackFraction = (double)nonBlack / count;
        var spread = maxLuma - minLuma;
        var isBlankOrUniform = (nonBlackFraction < 0.01 && meanLuma < 4.0) || spread < 2.0;

        return new FrameSignalStats(meanLuma, minLuma, maxLuma, nonBlackFraction, isBlankOrUniform);
    }

    private static string FormatStats(string mode, int width, int height, FrameSignalStats stats)
    {
        var spread = stats.MaxLuma - stats.MinLuma;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"[{mode}, {width}x{height}, luma={stats.MeanLuma:F1}, spread={spread:F0}, nonBlack={stats.NonBlackFraction * 100.0:F0}%]");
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

            string? usedMode = null;
            FrameSignalStats? stats = null;

            // Attempt 1: PW_RENDERFULLCONTENT (best for DWM/hardware-accelerated windows).
            if (PrintWindow(hWnd, memDc, PwRenderFullContent))
            {
                var scanLines = GetDIBits(memDc, bitmap, 0, (uint)height, buffer, ref bmi, DibRgbColors);
                if (scanLines == height)
                {
                    stats = AnalyzeBgraBuffer(buffer, width, height);
                    if (!stats.IsBlankOrUniform)
                        usedMode = "PW_RENDERFULLCONTENT";
                }
            }

            // Attempt 2: strict same-HWND fallback with flags=0 if Attempt 1 failed OR produced a blank/uniform frame.
            if (usedMode is null && PrintWindow(hWnd, memDc, 0))
            {
                var scanLines = GetDIBits(memDc, bitmap, 0, (uint)height, buffer, ref bmi, DibRgbColors);
                if (scanLines == height)
                {
                    var fallbackStats = AnalyzeBgraBuffer(buffer, width, height);
                    if (!fallbackStats.IsBlankOrUniform)
                    {
                        stats = fallbackStats;
                        usedMode = "flags=0";
                    }
                    else
                    {
                        stats = fallbackStats;
                        usedMode = "PW_RENDERFULLCONTENT+flags=0";
                    }
                }
            }

            if (stats is null)
            {
                Array.Clear(buffer, 0, buffer.Length);
                return Task.FromResult(new CaptureResult(
                    CaptureSurfaceState.NotInspectableProtected,
                    null,
                    $"print_window_failed_or_protected [{width}x{height}]"));
            }

            var detail = FormatStats(usedMode ?? "PW_RENDERFULLCONTENT", width, height, stats);
            if (stats.IsBlankOrUniform)
            {
                Array.Clear(buffer, 0, buffer.Length);
                return Task.FromResult(new CaptureResult(
                    CaptureSurfaceState.NotInspectableProtected,
                    null,
                    $"captured_frame_blank_or_black {detail}"));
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
                $"captured_hwnd_in_memory {detail}"));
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
