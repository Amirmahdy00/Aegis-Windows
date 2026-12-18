using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Aegis.Core;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Aegis.ActivityAgent;

/// <summary>
/// A single-window Windows Graphics Capture session. Frames are exposed synchronously
/// from a pooled, transient buffer and are cleared/returned as soon as subscribers finish.
/// No image is written to disk.
/// </summary>
internal sealed class WindowCaptureSession : IDisposable
{
    private const uint D3D11CreateDeviceBgraSupport = 0x20;
    private const uint D3D11CpuAccessRead = 0x20000;
    private const uint D3D11UsageStaging = 3;
    private const uint D3D11MapRead = 1;
    private const uint D3D11SdkVersion = 7;
    private const int D3D11GetDeviceRemovedReasonVtableSlot = 39;
    private const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
    private const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    private const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
    private const int DxgiErrorDriverInternal = unchecked((int)0x887A0020);
    private const int D3DDriverTypeHardware = 1;
    private const int D3DDriverTypeWarp = 5;
    private const uint MaximumPixels = 8_294_400; // 3840 × 2160

    private static readonly Guid GraphicsCaptureItemIid =
        new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid DxgiDeviceIid =
        new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid Direct3DDxgiInterfaceAccessIid =
        new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid D3D11Texture2DIid =
        new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private readonly object _frameLock = new();
    private readonly IntPtr _windowHandle;
    private readonly int _processId;
    private readonly string _executablePath;
    private readonly Func<IntPtr, int, string, bool> _isStillAuthorized;
    private readonly Action<CaptureStopDisposition> _requestStop;
    private readonly TimeSpan _minimumFrameInterval;

    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _captureSession;
    private IDirect3DDevice? _winRtDevice;
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _stagingTexture;
    private uint _stagingWidth;
    private uint _stagingHeight;
    private uint _stagingFormat;
    private int _captureWidth;
    private int _captureHeight;
    private long _lastFrameTimestamp;
    private long _frameSequence;
    private long _captureStartedTimestamp;
    private long _lastFrameArrivalTimestamp;
    private bool _disposed;
    private int _stopRequested;

    public event Action<CapturedWindowFrame>? FrameCaptured;

    public IntPtr WindowHandle => _windowHandle;
    public int ProcessId => _processId;
    public string ExecutablePath => _executablePath;
    public int MinimumFrameIntervalMilliseconds => (int)_minimumFrameInterval.TotalMilliseconds;

    public bool IsFrameStreamStalled(TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));

        if (_disposed || Volatile.Read(ref _stopRequested) != 0)
            return false;

        var referenceTimestamp = Interlocked.Read(ref _lastFrameArrivalTimestamp);
        if (referenceTimestamp == 0)
            referenceTimestamp = Interlocked.Read(ref _captureStartedTimestamp);

        if (referenceTimestamp == 0)
            return false;

        var timeoutTicks = (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        return Stopwatch.GetTimestamp() - referenceTimestamp >= timeoutTicks;
    }

    public bool IsFor(
        IntPtr windowHandle,
        int processId,
        string executablePath,
        int minimumFrameIntervalMilliseconds)
    {
        return !_disposed &&
               Volatile.Read(ref _stopRequested) == 0 &&
               _windowHandle == windowHandle &&
               _processId == processId &&
               MinimumFrameIntervalMilliseconds == minimumFrameIntervalMilliseconds &&
               string.Equals(
                   _executablePath,
                   Path.GetFullPath(executablePath),
                   StringComparison.OrdinalIgnoreCase);
    }

    public WindowCaptureSession(
        IntPtr windowHandle,
        int processId,
        string executablePath,
        TimeSpan minimumFrameInterval,
        Func<IntPtr, int, string, bool> isStillAuthorized,
        Action<CaptureStopDisposition> requestStop)
    {
        if (windowHandle == IntPtr.Zero)
            throw new ArgumentException("A valid window handle is required.", nameof(windowHandle));
        if (processId <= 0)
            throw new ArgumentOutOfRangeException(nameof(processId));
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath))
            throw new ArgumentException("An absolute executable path is required.", nameof(executablePath));
        if (minimumFrameInterval < TimeSpan.FromMilliseconds(250))
            throw new ArgumentOutOfRangeException(nameof(minimumFrameInterval));

        _windowHandle = windowHandle;
        _processId = processId;
        _executablePath = Path.GetFullPath(executablePath);
        _minimumFrameInterval = minimumFrameInterval;
        _isStillAuthorized = isStillAuthorized ?? throw new ArgumentNullException(nameof(isStillAuthorized));
        _requestStop = requestStop ?? throw new ArgumentNullException(nameof(requestStop));
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Volatile.Read(ref _stopRequested) != 0)
            throw new InvalidOperationException("The capture session has already been stopped.");

        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
            throw new PlatformNotSupportedException(
                "Window capture requires Windows 10 version 1903 (build 18362) or later.");

        if (!GraphicsCaptureSession.IsSupported())
            throw new NotSupportedException("Windows Graphics Capture is not supported on this device.");

        // Cursor exclusion was added in Windows 10 version 2004 (build 19041).
        // Refuse capture on older systems rather than silently capturing the pointer.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            throw new PlatformNotSupportedException(
                "Aegis requires Windows 10 version 2004 (build 19041) or later to guarantee cursor exclusion.");

        if (!_isStillAuthorized(_windowHandle, _processId, _executablePath))
            throw new InvalidOperationException("The selected application is no longer the active foreground window.");

        CreateD3DDevice();

        _item = CreateCaptureItemForWindow(_windowHandle);
        _captureWidth = _item.Size.Width;
        _captureHeight = _item.Size.Height;
        EnsureSupportedSize(_captureWidth, _captureHeight);

        _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _winRtDevice!,
            DirectXPixelFormat.B8G8R8A8UIntNormalized,
            2,
            _item.Size);

        _captureSession = _framePool.CreateCaptureSession(_item);
        _captureSession.IsCursorCaptureEnabled = false;

        _item.Closed += OnCaptureItemClosed;
        _framePool.FrameArrived += OnFrameArrived;

        _lastFrameTimestamp = 0;
        _captureStartedTimestamp = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _lastFrameArrivalTimestamp, 0);
        _captureSession.StartCapture();

        Trace.WriteLine(
            $"Aegis window capture started: HWND {_windowHandle}, PID {_processId}, {_captureWidth}x{_captureHeight}.");
    }

    private static GraphicsCaptureItem CreateCaptureItemForWindow(IntPtr windowHandle)
    {
        var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        var iid = GraphicsCaptureItemIid;
        Marshal.ThrowExceptionForHR(
            interop.CreateForWindow(windowHandle, ref iid, out var itemPointer));

        if (itemPointer == IntPtr.Zero)
            throw new InvalidOperationException("Windows Graphics Capture returned an empty capture item.");

        try
        {
            return MarshalInspectable<GraphicsCaptureItem>.FromAbi(itemPointer);
        }
        finally
        {
            Marshal.Release(itemPointer);
        }
    }

    private void CreateD3DDevice()
    {
        var result = D3D11CreateDevice(
            IntPtr.Zero,
            D3DDriverTypeHardware,
            IntPtr.Zero,
            D3D11CreateDeviceBgraSupport,
            IntPtr.Zero,
            0,
            D3D11SdkVersion,
            out _d3dDevice,
            out _,
            out _d3dContext);

        if (result < 0)
        {
            Trace.WriteLine(
                $"Aegis hardware D3D11 device creation failed (HRESULT 0x{result:X8}); trying the software WARP adapter.");

            ReleaseComObject(ref _d3dDevice);
            ReleaseComObject(ref _d3dContext);

            result = D3D11CreateDevice(
                IntPtr.Zero,
                D3DDriverTypeWarp,
                IntPtr.Zero,
                D3D11CreateDeviceBgraSupport,
                IntPtr.Zero,
                0,
                D3D11SdkVersion,
                out _d3dDevice,
                out _,
                out _d3dContext);
        }

        if (result < 0)
            Trace.WriteLine($"Aegis WARP D3D11 device creation failed (HRESULT 0x{result:X8}).");
        else if (_d3dDevice != IntPtr.Zero)
            Trace.WriteLine("Aegis initialized the WARP D3D11 fallback device.");

        Marshal.ThrowExceptionForHR(result);

        IntPtr dxgiDevice = IntPtr.Zero;
        IntPtr inspectableDevice = IntPtr.Zero;

        try
        {
            var iid = DxgiDeviceIid;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(_d3dDevice, in iid, out dxgiDevice));
            Marshal.ThrowExceptionForHR(
                CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out inspectableDevice));

            _winRtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectableDevice);
        }
        finally
        {
            ReleaseComObject(ref inspectableDevice);
            ReleaseComObject(ref dxgiDevice);
        }
    }

    private void OnCaptureItemClosed(GraphicsCaptureItem sender, object args)
    {
        RequestStopOnce("The selected application window was closed.");
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        lock (_frameLock)
        {
            if (_disposed || Volatile.Read(ref _stopRequested) != 0)
                return;

            Direct3D11CaptureFrame? frame = null;
            try
            {
                // Drain pending frames and keep only the newest one. This avoids
                // analyzing stale content if the callback was delayed or coalesced.
                while (true)
                {
                    var nextFrame = sender.TryGetNextFrame();
                    if (nextFrame is null)
                        break;

                    frame?.Dispose();
                    frame = nextFrame;
                }

                if (frame is null)
                    return;

                // Count only frames actually dequeued from the frame pool as proof
                // of a live stream; a callback alone is not sufficient evidence.
                Interlocked.Exchange(ref _lastFrameArrivalTimestamp, Stopwatch.GetTimestamp());

                var now = Stopwatch.GetTimestamp();
                var minimumTicks = (long)(_minimumFrameInterval.TotalSeconds * Stopwatch.Frequency);
                if (_lastFrameTimestamp != 0 && now - _lastFrameTimestamp < minimumTicks)
                    return;

                if (!_isStillAuthorized(_windowHandle, _processId, _executablePath))
                {
                    RequestStopOnce("The selected application is no longer foreground or active.");
                    return;
                }

                var contentSize = frame.ContentSize;
                if (contentSize.Width <= 0 || contentSize.Height <= 0)
                    return;

                if (contentSize.Width != _captureWidth || contentSize.Height != _captureHeight)
                {
                    // GraphicsCaptureItem has no SizeChanged event. The incoming frame's
                    // ContentSize is the authoritative signal for resize/DPI-driven changes.
                    EnsureSupportedSize(contentSize.Width, contentSize.Height);
                    // Release the frame before Recreate discards the frame-pool buffers.
                    frame.Dispose();
                    frame = null;
                    sender.Recreate(
                        _winRtDevice!,
                        DirectXPixelFormat.B8G8R8A8UIntNormalized,
                        2,
                        contentSize);
                    _captureWidth = contentSize.Width;
                    _captureHeight = contentSize.Height;
                    ReleaseComObject(ref _stagingTexture);
                    _lastFrameTimestamp = now;
                    Trace.WriteLine($"Aegis capture window resized to {_captureWidth}x{_captureHeight}.");
                    return;
                }

                var captured = CopyFrameToMemory(frame);
                _lastFrameTimestamp = now;
                try
                {
                    // Re-check authorization after the GPU readback as focus can
                    // change while the frame is being copied into transient memory.
                    if (!_isStillAuthorized(_windowHandle, _processId, _executablePath))
                    {
                        RequestStopOnce("The selected application lost foreground authorization before frame delivery.");
                        return;
                    }

                    FrameCaptured?.Invoke(captured);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Aegis frame consumer could not process a captured frame: {ex.Message}");
                }
                finally
                {
                    captured.Dispose();
                }
            }
            catch (Exception ex) when (
                ex is not OutOfMemoryException and not AccessViolationException)
            {
                Trace.WriteLine(
                    $"Aegis window capture stopped after a frame error: {DescribeCaptureFailure(ex)}");
                RequestStopOnce(
                    "Window capture became unavailable.",
                    IsRetryableFailure(ex)
                        ? CaptureStopDisposition.RetryableFailure
                        : CaptureStopDisposition.PermanentFailure);
            }
            finally
            {
                frame?.Dispose();
            }
        }
    }

    private string DescribeCaptureFailure(Exception exception)
    {
        if (exception is not COMException comException)
            return $"{exception.GetType().Name}: {exception.Message}";

        var deviceRemovedReason = TryGetDeviceRemovedReason();
        var deviceLost =
            IsDeviceLostHresult(comException.HResult) ||
            IsDeviceLostHresult(deviceRemovedReason);

        return
            $"Direct3D/WinRT COM failure HRESULT 0x{comException.HResult:X8}; " +
            $"device removed reason 0x{deviceRemovedReason:X8}; " +
            $"device-lost={deviceLost}.";
    }

    private int TryGetDeviceRemovedReason()
    {
        if (_d3dDevice == IntPtr.Zero)
            return 0;

        try
        {
            var getReason = GetVtableMethod<GetDeviceRemovedReasonDelegate>(
                _d3dDevice,
                D3D11GetDeviceRemovedReasonVtableSlot);
            return getReason(_d3dDevice);
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException or
            MarshalDirectiveException or TypeLoadException)
        {
            Trace.WriteLine($"Aegis could not query the D3D11 device removal reason: {ex.GetType().Name}.");
            return 0;
        }
    }

    private static bool IsDeviceLostHresult(int hresult) =>
        hresult == DxgiErrorDeviceHung ||
        hresult == DxgiErrorDeviceRemoved ||
        hresult == DxgiErrorDeviceReset ||
        hresult == DxgiErrorDriverInternal;

    private CapturedWindowFrame CopyFrameToMemory(Direct3D11CaptureFrame frame)
    {
        var surfacePointer = MarshalInterface<IDirect3DSurface>.FromManaged(frame.Surface);
        IntPtr accessPointer = IntPtr.Zero;
        IntPtr texturePointer = IntPtr.Zero;

        try
        {
            var accessIid = Direct3DDxgiInterfaceAccessIid;
            Marshal.ThrowExceptionForHR(
                Marshal.QueryInterface(surfacePointer, in accessIid, out accessPointer));

            var getInterface = GetVtableMethod<GetDxgiInterfaceDelegate>(accessPointer, 3);
            var textureIid = D3D11Texture2DIid;
            Marshal.ThrowExceptionForHR(getInterface(accessPointer, ref textureIid, out texturePointer));

            if (texturePointer == IntPtr.Zero)
                throw new InvalidOperationException("The capture surface did not expose a Direct3D 11 texture.");

            var getDescription = GetVtableMethod<GetTextureDescriptionDelegate>(texturePointer, 10);
            getDescription(texturePointer, out var sourceDescription);

            if (sourceDescription.Format != (uint)DxgiFormat.B8G8R8A8Unorm)
                throw new NotSupportedException($"Unsupported capture pixel format: {sourceDescription.Format}.");

            var textureWidth = checked((int)sourceDescription.Width);
            var textureHeight = checked((int)sourceDescription.Height);
            EnsureSupportedSize(textureWidth, textureHeight);

            // The texture may contain pixels outside ContentSize. Those pixels are
            // undefined, so only copy the valid top-left content rectangle.
            var contentSize = frame.ContentSize;
            var width = checked(contentSize.Width);
            var height = checked(contentSize.Height);
            if (width <= 0 || height <= 0 || width > textureWidth || height > textureHeight)
                throw new InvalidOperationException("The captured content size exceeds its Direct3D texture bounds.");

            var minimumTextureRowBytes = checked(textureWidth * 4);
            var stride = checked(width * 4);

            EnsureStagingTexture(sourceDescription);

            var copyResource = GetVtableMethod<CopyResourceDelegate>(_d3dContext, 47);
            copyResource(_d3dContext, _stagingTexture, texturePointer);

            var map = GetVtableMethod<MapDelegate>(_d3dContext, 14);
            var unmap = GetVtableMethod<UnmapDelegate>(_d3dContext, 15);
            Marshal.ThrowExceptionForHR(
                map(_d3dContext, _stagingTexture, 0, D3D11MapRead, 0, out var mapped));

            try
            {
                if (mapped.Data == IntPtr.Zero || mapped.RowPitch < (uint)minimumTextureRowBytes)
                    throw new InvalidOperationException("Direct3D returned an invalid mapped frame layout.");

                var byteCount = checked(stride * height);
                var rentedBuffer = ArrayPool<byte>.Shared.Rent(byteCount);

                try
                {
                    for (var y = 0; y < height; y++)
                    {
                        var sourceRow = IntPtr.Add(mapped.Data, checked((int)((long)y * mapped.RowPitch)));
                        Marshal.Copy(sourceRow, rentedBuffer, y * stride, stride);
                    }

                    var possiblyBlankOrProtected = IsLikelyBlankOrProtectedFrame(
                        rentedBuffer, width, height, stride);

                    return new CapturedWindowFrame(
                        rentedBuffer,
                        byteCount,
                        width,
                        height,
                        stride,
                        _windowHandle,
                        _processId,
                        Interlocked.Increment(ref _frameSequence),
                        DateTimeOffset.UtcNow,
                        possiblyBlankOrProtected);
                }
                catch
                {
                    ArrayPool<byte>.Shared.Return(rentedBuffer, clearArray: true);
                    throw;
                }
            }
            finally
            {
                // A successful Map must always be paired with Unmap, including
                // validation/allocation failures before the pixel copy begins.
                unmap(_d3dContext, _stagingTexture, 0);
            }
        }
        finally
        {
            ReleaseComObject(ref texturePointer);
            ReleaseComObject(ref accessPointer);
            ReleaseComObject(ref surfacePointer);
        }
    }

    private void EnsureStagingTexture(D3D11Texture2DDescription source)
    {
        if (_stagingTexture != IntPtr.Zero &&
            _stagingWidth == source.Width &&
            _stagingHeight == source.Height &&
            _stagingFormat == source.Format)
        {
            return;
        }

        ReleaseComObject(ref _stagingTexture);

        var staging = source;
        staging.MipLevels = 1;
        staging.ArraySize = 1;
        staging.SampleCount = 1;
        staging.SampleQuality = 0;
        staging.Usage = D3D11UsageStaging;
        staging.BindFlags = 0;
        staging.CpuAccessFlags = D3D11CpuAccessRead;
        staging.MiscFlags = 0;

        var createTexture = GetVtableMethod<CreateTexture2DDelegate>(_d3dDevice, 5);
        Marshal.ThrowExceptionForHR(createTexture(_d3dDevice, ref staging, IntPtr.Zero, out _stagingTexture));

        _stagingWidth = source.Width;
        _stagingHeight = source.Height;
        _stagingFormat = source.Format;
    }

    private static bool IsLikelyBlankOrProtectedFrame(byte[] pixels, int width, int height, int stride)
    {
        // Sample a small grid only. A near-black result is a warning, not proof that
        // capture failed; legitimate dark content must remain available to the classifier.
        const byte NearBlackThreshold = 8;
        const int SamplesPerAxis = 8;

        for (var sampleY = 0; sampleY < SamplesPerAxis; sampleY++)
        {
            var y = (int)((long)sampleY * (height - 1) / (SamplesPerAxis - 1));
            for (var sampleX = 0; sampleX < SamplesPerAxis; sampleX++)
            {
                var x = (int)((long)sampleX * (width - 1) / (SamplesPerAxis - 1));
                var offset = checked(y * stride + x * 4);
                if (pixels[offset] > NearBlackThreshold ||
                    pixels[offset + 1] > NearBlackThreshold ||
                    pixels[offset + 2] > NearBlackThreshold)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void EnsureSupportedSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("The selected window has no capturable content.");

        var pixels = (long)width * height;
        if (pixels > MaximumPixels)
        {
            throw new NotSupportedException(
                $"The selected window is {width}x{height}; capture is limited to 4K-class frames.");
        }
    }

    internal static bool IsRetryableFailure(Exception exception) =>
        exception is COMException or InvalidOperationException or
        System.ComponentModel.Win32Exception;

    private void RequestStopOnce(
        string reason,
        CaptureStopDisposition disposition = CaptureStopDisposition.StopOnly)
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) != 0)
            return;

        Trace.WriteLine($"Aegis capture stop requested: {reason} ({disposition}).");
        _requestStop(disposition);
    }

    public void Dispose()
    {
        lock (_frameLock)
        {
            if (_disposed)
                return;

            _disposed = true;

            if (_framePool is not null)
                _framePool.FrameArrived -= OnFrameArrived;
            if (_item is not null)
            {
                _item.Closed -= OnCaptureItemClosed;
            }

            _captureSession?.Dispose();
            _captureSession = null;

            _framePool?.Dispose();
            _framePool = null;

            // GraphicsCaptureItem is not IDisposable in the .NET WinRT projection.
            // Unsubscribe from Closed above and release the managed reference here.
            _item = null;

            _winRtDevice?.Dispose();
            _winRtDevice = null;

            ReleaseComObject(ref _stagingTexture);
            ReleaseComObject(ref _d3dContext);
            ReleaseComObject(ref _d3dDevice);
        }

        Trace.WriteLine($"Aegis window capture stopped: HWND {_windowHandle}, PID {_processId}.");
    }

    private static T GetVtableMethod<T>(IntPtr comObject, int slot) where T : Delegate
    {
        var vtable = Marshal.ReadIntPtr(comObject);
        var method = Marshal.ReadIntPtr(vtable, checked(slot * IntPtr.Size));
        return Marshal.GetDelegateForFunctionPointer<T>(method);
    }

    private static void ReleaseComObject(ref IntPtr comObject)
    {
        if (comObject == IntPtr.Zero)
            return;

        Marshal.Release(comObject);
        comObject = IntPtr.Zero;
    }

    private enum DxgiFormat : uint
    {
        B8G8R8A8Unorm = 87
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11Texture2DDescription
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11MappedSubresource
    {
        public IntPtr Data;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDeviceRemovedReasonDelegate(IntPtr device);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateTexture2DDelegate(
        IntPtr device,
        ref D3D11Texture2DDescription description,
        IntPtr initialData,
        out IntPtr texture);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetTextureDescriptionDelegate(
        IntPtr texture,
        out D3D11Texture2DDescription description);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void CopyResourceDelegate(
        IntPtr context,
        IntPtr destination,
        IntPtr source);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MapDelegate(
        IntPtr context,
        IntPtr resource,
        uint subresource,
        uint mapType,
        uint mapFlags,
        out D3D11MappedSubresource mapped);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UnmapDelegate(
        IntPtr context,
        IntPtr resource,
        uint subresource);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDxgiInterfaceDelegate(
        IntPtr access,
        ref Guid iid,
        out IntPtr result);

    [ComImport]
    [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        [PreserveSig]
        int CreateForWindow(IntPtr window, [In] ref Guid iid, out IntPtr result);

        [PreserveSig]
        int CreateForMonitor(IntPtr monitor, [In] ref Guid iid, out IntPtr result);
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr adapter,
        int driverType,
        IntPtr software,
        uint flags,
        IntPtr featureLevels,
        uint featureLevelsCount,
        uint sdkVersion,
        out IntPtr device,
        out int featureLevel,
        out IntPtr immediateContext);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(
        IntPtr dxgiDevice,
        out IntPtr graphicsDevice);
}

/// <summary>
/// A transient BGRA8 window frame. Its pooled pixel buffer is cleared and returned
/// immediately after synchronous subscribers finish handling FrameCaptured. A sampled
/// near-black hint lets downstream inference abstain on likely protected/blank frames.
/// </summary>
internal sealed class CapturedWindowFrame : IDisposable
{
    private byte[]? _buffer;

    internal CapturedWindowFrame(
        byte[] buffer,
        int byteCount,
        int width,
        int height,
        int stride,
        IntPtr windowHandle,
        int processId,
        long sequence,
        DateTimeOffset capturedAtUtc,
        bool isLikelyBlankOrProtected)
    {
        _buffer = buffer;
        ByteCount = byteCount;
        Width = width;
        Height = height;
        Stride = stride;
        WindowHandle = windowHandle;
        ProcessId = processId;
        Sequence = sequence;
        CapturedAtUtc = capturedAtUtc;
        IsLikelyBlankOrProtected = isLikelyBlankOrProtected;
    }

    public ReadOnlyMemory<byte> Pixels =>
        _buffer is null
            ? throw new ObjectDisposedException(nameof(CapturedWindowFrame))
            : _buffer.AsMemory(0, ByteCount);

    public int ByteCount { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public IntPtr WindowHandle { get; }
    public int ProcessId { get; }
    public long Sequence { get; }
    public DateTimeOffset CapturedAtUtc { get; }
    public bool IsLikelyBlankOrProtected { get; }

    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null)
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
    }
}


internal enum CaptureStopDisposition
{
    StopOnly = 0,
    RetryableFailure = 1,
    PermanentFailure = 2
}
