using System.Text.Json;
using Aegis.Capture;
using Aegis.SharedContracts;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Aegis.Inference;

/// <summary>
/// On-device ONNX Runtime CPU classifier/detector with strict fail-closed manifest &amp; SHA-256 verification.
/// Supports relative model paths resolved against the manifest directory, configurable normalization
/// (ZeroToOne / MinusOneToOne / CaffeBgrMean), Stretch or Letterbox (gray 114 pad) resizing,
/// optional resize-before-center-crop, explicit CropRect (Motion ROI / Uniform Border Auto-Crop),
/// classification Softmax, YOLOv8 object-detection post-processing (NudeNet v3 320n.onnx),
/// and explicit session-init error reporting.
/// </summary>
public sealed class OnnxContentClassifier : IContentClassifier, IDisposable
{
    private readonly ModelManifest? _manifest;
    private readonly int _cpuThreadLimit;
    private readonly bool _isBgra;
    private readonly int _positiveClassIndex;
    private readonly TensorLayout _layout;
    private readonly NormalizationMode _normalization;
    private readonly ResizeMode _resizeMode;
    private readonly bool _applySoftmax;
    private readonly bool _isYoloV8;
    private readonly HashSet<int> _targetLabelIndices;
    private readonly float _detectionConfidenceThreshold;
    private readonly float _nmsIouThreshold;
    private readonly object _gate = new();

    private InferenceSession? _session;
    private string? _inputName;
    private bool _disposed;

    public ModelVerificationResult Verification { get; }

    /// <summary>
    /// Populated when manifest verification succeeded (or manifest parsing failed)
    /// but the ONNX InferenceSession could not be initialized.
    /// </summary>
    public string? SessionError { get; private set; }

    /// <summary>
    /// Human-readable diagnostic combining verification and session initialization status.
    /// </summary>
    public string StatusReason => IsModelReady
        ? Verification.ReasonCode
        : !string.IsNullOrWhiteSpace(SessionError)
            ? SessionError!
            : Verification.ReasonCode;

    public bool IsModelReady => !_disposed && Verification.IsVerified && _session is not null;

    public OnnxContentClassifier(
        ModelManifest? manifest,
        int cpuThreadLimit = 2,
        bool isBgra = true,
        int positiveClassIndex = 1,
        TensorLayout layout = TensorLayout.Nchw,
        string? manifestDirectory = null,
        string? loadError = null)
    {
        _manifest = manifest;
        _cpuThreadLimit = Math.Max(1, cpuThreadLimit);
        _isBgra = isBgra;
        _positiveClassIndex = manifest is not null ? Math.Max(0, manifest.PositiveLabelIndex) : Math.Max(0, positiveClassIndex);
        _layout = ParseLayout(manifest?.Layout, layout);
        _normalization = ParseNormalization(manifest?.Normalization);
        _resizeMode = ParseResizeMode(manifest?.ResizeMode);
        _applySoftmax = manifest?.ApplySoftmax ?? false;
        _isYoloV8 = string.Equals(manifest?.OutputFormat, "YoloV8", StringComparison.OrdinalIgnoreCase);
        _targetLabelIndices = manifest?.TargetLabelIndices is { Length: > 0 } configured
            ? configured.Where(i => i >= 0).ToHashSet()
            : YoloV8PostProcessor.DefaultExposedTargetIndices.ToHashSet();
        _detectionConfidenceThreshold = manifest is not null && float.IsFinite(manifest.DetectionConfidenceThreshold)
            ? Math.Clamp(manifest.DetectionConfidenceThreshold, 0.0f, 1.0f)
            : 0.25f;
        _nmsIouThreshold = manifest is not null && float.IsFinite(manifest.NmsIouThreshold)
            ? Math.Clamp(manifest.NmsIouThreshold, 0.05f, 0.95f)
            : 0.45f;

        SessionError = loadError;
        Verification = ModelManifestVerifier.Verify(manifest, manifestDirectory);
        if (Verification.IsVerified && !string.IsNullOrWhiteSpace(Verification.ResolvedModelPath))
        {
            TryInitializeSession(Verification.ResolvedModelPath);
        }
    }

    public static OnnxContentClassifier FromManifestFile(string? manifestPath, int cpuThreadLimit = 2)
    {
        if (string.IsNullOrWhiteSpace(manifestPath))
            return new OnnxContentClassifier(null, cpuThreadLimit, loadError: "manifest_path_not_configured");

        if (!File.Exists(manifestPath))
            return new OnnxContentClassifier(null, cpuThreadLimit, loadError: $"manifest_file_not_found: {manifestPath}");

        try
        {
            var json = File.ReadAllText(manifestPath);
            // Strip leading UTF-8 BOM if present (e.g. written by Windows PowerShell 5.1 Set-Content -Encoding UTF8).
            if (json.Length > 0 && json[0] == '\uFEFF')
                json = json[1..];

            var manifest = JsonSerializer.Deserialize<ModelManifest>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            var manifestDir = Path.GetDirectoryName(Path.GetFullPath(manifestPath));
            return new OnnxContentClassifier(manifest, cpuThreadLimit, manifestDirectory: manifestDir);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new OnnxContentClassifier(null, cpuThreadLimit, loadError: $"manifest_load_error ({ex.GetType().Name}): {ex.Message}");
        }
    }

    public static float[] Softmax(ReadOnlySpan<float> logits)
    {
        if (logits.Length == 0)
            return Array.Empty<float>();

        var maxLogit = logits[0];
        for (var i = 1; i < logits.Length; i++)
        {
            if (logits[i] > maxLogit)
                maxLogit = logits[i];
        }

        var exps = new float[logits.Length];
        var sum = 0.0;
        for (var i = 0; i < logits.Length; i++)
        {
            var e = Math.Exp(logits[i] - maxLogit);
            exps[i] = (float)e;
            sum += e;
        }

        if (sum <= 0.0 || !double.IsFinite(sum))
            return new float[logits.Length];

        for (var i = 0; i < exps.Length; i++)
            exps[i] = (float)(exps[i] / sum);

        return exps;
    }

    private static TensorLayout ParseLayout(string? layout, TensorLayout fallback) =>
        string.Equals(layout, "Nhwc", StringComparison.OrdinalIgnoreCase) ? TensorLayout.Nhwc :
        string.Equals(layout, "Nchw", StringComparison.OrdinalIgnoreCase) ? TensorLayout.Nchw :
        fallback;

    private static NormalizationMode ParseNormalization(string? normalization) =>
        string.Equals(normalization, "CaffeBgrMean", StringComparison.OrdinalIgnoreCase)
            ? NormalizationMode.CaffeBgrMean
            : string.Equals(normalization, "MinusOneToOne", StringComparison.OrdinalIgnoreCase)
                ? NormalizationMode.MinusOneToOne
                : NormalizationMode.ZeroToOne;

    private static ResizeMode ParseResizeMode(string? resizeMode) =>
        string.Equals(resizeMode, "Letterbox", StringComparison.OrdinalIgnoreCase)
            ? ResizeMode.Letterbox
            : ResizeMode.Stretch;

    private void TryInitializeSession(string resolvedModelPath)
    {
        try
        {
            var fullModelPath = Path.GetFullPath(resolvedModelPath);
            var options = new SessionOptions
            {
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 2),
                InterOpNumThreads = 1,
                EnableCpuMemArena = false,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
            };

            _session = new InferenceSession(fullModelPath, options);
            _inputName = _session.InputMetadata.Keys.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(_inputName))
            {
                SessionError = "onnx_session_no_input_metadata";
                _session.Dispose();
                _session = null;
                return;
            }

            SessionError = null;
        }
        catch (Exception ex)
        {
            var inner = ex.InnerException is not null
                ? $" | Inner ({ex.InnerException.GetType().Name}): {ex.InnerException.Message}"
                : string.Empty;
            SessionError = $"onnx_init_failed ({ex.GetType().Name}): {ex.Message}{inner}";
            _session?.Dispose();
            _session = null;
        }
    }

    public Task<InferenceScore> ClassifyAsync(CapturedFrame frame, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        float[]? tensorData = null;
        try
        {
            if (!IsModelReady || _manifest is null || _session is null || string.IsNullOrWhiteSpace(_inputName))
            {
                return Task.FromResult(new InferenceScore(
                    frame.Metadata.FrameId,
                    frame.Metadata.InstanceId,
                    frame.Metadata.CapturedAtUtc,
                    nowUtc,
                    0.0,
                    ClassifierStatus.ModelUnavailable,
                    StatusReason));
            }

            tensorData = ImagePreprocessor.PreprocessToFloatTensor(
                frame.Buffer.Span,
                frame.Metadata.Width,
                frame.Metadata.Height,
                _manifest.InputWidth,
                _manifest.InputHeight,
                _isBgra,
                _layout,
                _normalization,
                _manifest.ResizeBeforeCropSize,
                _resizeMode,
                cropRect: frame.RegionOfInterest);

            var shape = _layout == TensorLayout.Nchw
                ? new[] { 1, 3, _manifest.InputHeight, _manifest.InputWidth }
                : new[] { 1, _manifest.InputHeight, _manifest.InputWidth, 3 };

            var dense = new DenseTensor<float>(tensorData, shape);
            var input = NamedOnnxValue.CreateFromTensor(_inputName, dense);

            float[] outputs;
            int[] outputDims;
            lock (_gate)
            {
                if (_disposed || _session is null)
                {
                    return Task.FromResult(new InferenceScore(
                        frame.Metadata.FrameId,
                        frame.Metadata.InstanceId,
                        frame.Metadata.CapturedAtUtc,
                        nowUtc,
                        0.0,
                        ClassifierStatus.ModelUnavailable,
                        "classifier_disposed"));
                }

                using var results = _session.Run(new[] { input });
                var outputTensor = results.First().AsTensor<float>();
                outputDims = outputTensor.Dimensions.ToArray();
                outputs = outputTensor.ToArray();
            }

            double clamped;
            if (_isYoloV8)
            {
                var numClasses = _manifest.Labels.Count > 0
                    ? _manifest.Labels.Count
                    : YoloV8PostProcessor.NudeNetV3Labels.Length;

                clamped = YoloV8PostProcessor.ComputeMaxTargetScore(
                    outputs,
                    outputDims,
                    numClasses,
                    _targetLabelIndices,
                    _detectionConfidenceThreshold,
                    _nmsIouThreshold);
            }
            else
            {
                var scores = _applySoftmax ? Softmax(outputs) : outputs;
                var rawScore = scores.Length == 0
                    ? 0.0
                    : scores[Math.Min(_positiveClassIndex, scores.Length - 1)];

                clamped = double.IsFinite(rawScore) ? Math.Clamp(rawScore, 0.0, 1.0) : 0.0;
            }

            return Task.FromResult(new InferenceScore(
                frame.Metadata.FrameId,
                frame.Metadata.InstanceId,
                frame.Metadata.CapturedAtUtc,
                nowUtc,
                clamped,
                ClassifierStatus.Ok));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new InferenceScore(
                frame.Metadata.FrameId,
                frame.Metadata.InstanceId,
                frame.Metadata.CapturedAtUtc,
                nowUtc,
                0.0,
                ClassifierStatus.Error,
                $"onnx_inference_error ({ex.GetType().Name}): {ex.Message}"));
        }
        finally
        {
            ImagePreprocessor.ClearTensor(tensorData);
            frame.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _session?.Dispose();
            _session = null;
            _disposed = true;
        }
    }
}
