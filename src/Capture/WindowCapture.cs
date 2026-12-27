using Aegis.SharedContracts;

namespace Aegis.Capture;

/// <summary>
/// Integer pixel bounding box inside a captured frame (in-memory only, zero persistence).
/// </summary>
public readonly record struct CropRect(int X, int Y, int Width, int Height);

/// <summary>
/// Volatile in-memory captured frame wrapper.
/// Zeroes its backing buffer on Dispose() to enforce zero frame persistence.
/// </summary>
public sealed class CapturedFrame : IDisposable
{
    private byte[]? _buffer;
    private bool _disposed;

    public CapturedFrame(FrameMetadata metadata, byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(buffer);
        Metadata = metadata;
        _buffer = buffer;
    }

    public FrameMetadata Metadata { get; }

    /// <summary>
    /// Optional region-of-interest crop box (e.g., Motion ROI or Uniform Border Auto-Crop)
    /// consumed directly by ImagePreprocessor without allocating a cropped copy buffer.
    /// </summary>
    public CropRect? RegionOfInterest { get; set; }

    public ReadOnlyMemory<byte> Buffer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _buffer ?? Array.Empty<byte>();
        }
    }

    public bool IsDisposed => _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        if (_buffer is not null)
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            _buffer = null;
        }
        RegionOfInterest = null;
        _disposed = true;
    }
}

public sealed record CaptureResult(
    CaptureSurfaceState SurfaceState,
    CapturedFrame? Frame,
    string ReasonCode);

/// <summary>
/// Window-specific capture adapter contract.
/// Invariant: Implementations must NEVER fall back to whole-desktop capture or persist frames to disk.
/// </summary>
public interface IWindowCaptureAdapter
{
    bool AllowWholeDesktopFallback { get; }
    Task<CaptureResult> CaptureTargetWindowAsync(ProcessInstanceId targetInstance, CancellationToken cancellationToken);
    void Stop();
}

/// <summary>
/// Windows Graphics Capture (WGC) adapter stub.
/// Live WGC window capture requires an interactive Windows 10/11 desktop session with GraphicsCaptureItem interop.
/// Fails closed by returning NotInspectableUnavailable instead of falling back to whole-desktop capture.
/// </summary>
public sealed class WindowsGraphicsCaptureAdapterStub : IWindowCaptureAdapter
{
    public bool AllowWholeDesktopFallback => false;
    public bool IsStopped { get; private set; }

    public Task<CaptureResult> CaptureTargetWindowAsync(ProcessInstanceId targetInstance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targetInstance);
        cancellationToken.ThrowIfCancellationRequested();
        IsStopped = false;

        // Honest fail-closed state: interactive WGC interop is not yet validated on a live Windows desktop.
        return Task.FromResult(new CaptureResult(
            CaptureSurfaceState.NotInspectableUnavailable,
            Frame: null,
            ReasonCode: "wgc_interop_requires_interactive_windows_session"));
    }

    public void Stop()
    {
        IsStopped = true;
    }
}
