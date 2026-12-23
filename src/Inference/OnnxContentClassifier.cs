using System.Text.Json;
using Aegis.Capture;
using Aegis.SharedContracts;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Aegis.Inference;

/// <summary>
/// On-device ONNX Runtime CPU classifier with strict fail-closed manifest &amp; SHA-256 verification.
/// Never downloads model weights, never writes frames to disk, and always zeroes/disposes buffers.
/// </summary>
public sealed class OnnxContentClassifier : IContentClassifier, IDisposable
{
    private readonly ModelManifest? _manifest;
    private readonly int _cpuThreadLimit;
    private readonly bool _isBgra;
    private readonly int _positiveClassIndex;
    private readonly TensorLayout _layout;
    private readonly object _gate = new();

    private InferenceSession? _session;
    private string? _inputName;
    private bool _disposed;

    public ModelVerificationResult Verification { get; }

    public bool IsModelReady => !_disposed && Verification.IsVerified && _session is not null;

    public OnnxContentClassifier(
        ModelManifest? manifest,
        int cpuThreadLimit = 2,
        bool isBgra = true,
        int positiveClassIndex = 1,
        TensorLayout layout = TensorLayout.Nchw)
    {
        _manifest = manifest;
        _cpuThreadLimit = Math.Max(1, cpuThreadLimit);
        _isBgra = isBgra;
        _positiveClassIndex = Math.Max(0, positiveClassIndex);
        _layout = layout;

        Verification = ModelManifestVerifier.Verify(manifest);
        if (Verification.IsVerified && manifest is not null)
        {
            TryInitializeSession(manifest);
        }
    }

    public static OnnxContentClassifier FromManifestFile(string? manifestPath, int cpuThreadLimit = 2)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
            return new OnnxContentClassifier(null, cpuThreadLimit);

        try
        {
            var json = File.ReadAllText(manifestPath);
            var manifest = JsonSerializer.Deserialize<ModelManifest>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            return new OnnxContentClassifier(manifest, cpuThreadLimit);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new OnnxContentClassifier(null, cpuThreadLimit);
        }
    }

    private void TryInitializeSession(ModelManifest manifest)
    {
        try
        {
            var options = new SessionOptions
            {
                IntraOpNumThreads = _cpuThreadLimit,
                InterOpNumThreads = 1,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
            };

            _session = new InferenceSession(manifest.ModelPath, options);
            _inputName = _session.InputMetadata.Keys.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(_inputName))
            {
                _session.Dispose();
                _session = null;
            }
        }
        catch
        {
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
                    Verification.ReasonCode));
            }

            tensorData = ImagePreprocessor.PreprocessToFloatTensor(
                frame.Buffer.Span,
                frame.Metadata.Width,
                frame.Metadata.Height,
                _manifest.InputWidth,
                _manifest.InputHeight,
                _isBgra,
                _layout);

            var shape = _layout == TensorLayout.Nchw
                ? new[] { 1, 3, _manifest.InputHeight, _manifest.InputWidth }
                : new[] { 1, _manifest.InputHeight, _manifest.InputWidth, 3 };

            var dense = new DenseTensor<float>(tensorData, shape);
            var input = NamedOnnxValue.CreateFromTensor(_inputName, dense);

            float[] outputs;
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
                outputs = results.First().AsEnumerable<float>().ToArray();
            }

            var rawScore = outputs.Length == 0
                ? 0.0
                : outputs[Math.Min(_positiveClassIndex, outputs.Length - 1)];

            var clamped = double.IsFinite(rawScore) ? Math.Clamp(rawScore, 0.0, 1.0) : 0.0;

            return Task.FromResult(new InferenceScore(
                frame.Metadata.FrameId,
                frame.Metadata.InstanceId,
                frame.Metadata.CapturedAtUtc,
                nowUtc,
                clamped,
                ClassifierStatus.Ok));
        }
        catch
        {
            return Task.FromResult(new InferenceScore(
                frame.Metadata.FrameId,
                frame.Metadata.InstanceId,
                frame.Metadata.CapturedAtUtc,
                nowUtc,
                0.0,
                ClassifierStatus.Error,
                "onnx_inference_error_fail_closed"));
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
