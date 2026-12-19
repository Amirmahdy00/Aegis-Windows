using System.Diagnostics;
using Aegis.Core;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Aegis.ActivityAgent;

/// <summary>
/// Offline, lazy-loaded ONNX classifier for Falconsai/nsfw_image_detection (Apache-2.0).
/// Input contract: BGRA8 frames preprocessed in memory to float32 NCHW [1, 3, 224, 224]
/// RGB normalized to [-1, 1]. Output: 2-class logits {0: NonAdult, 1: Adult}.
/// No frames are persisted to disk and transient input buffers are cleared after every run.
/// </summary>
internal sealed class OnnxContentClassifier : IDisposable
{
    private const int ModelInputSize = 224;
    private const int ChannelCount = 3;
    private const int PlaneSize = ModelInputSize * ModelInputSize;
    private const int TensorElementCount = ChannelCount * PlaneSize;
    private const float ByteToSignedUnitScale = 2f / 255f;
    private const double MinimumConfidenceMargin = 0.10d;
    private const int MissingModelRetryIntervalSeconds = 30;
    private const int LoadErrorRetryIntervalSeconds = 60;
    private const string PreferredInputName = "pixel_values";
    private const string PreferredOutputName = "logits";

    private readonly object _sync = new();
    private readonly int[] _inputDimensions = { 1, ChannelCount, ModelInputSize, ModelInputSize };

    private InferenceSession? _session;
    private float[]? _inputBuffer;
    private string _inputName = PreferredInputName;
    private string _outputName = PreferredOutputName;
    private AiEngineState _state = AiEngineState.Unloaded;
    private string? _lastDiagnostic;
    private DateTimeOffset _nextLoadAttemptUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public AiEngineState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public string? LastDiagnostic
    {
        get
        {
            lock (_sync)
            {
                return _lastDiagnostic;
            }
        }
    }

    public ContentClassificationResult Classify(CapturedWindowFrame? frame)
    {
        if (frame is null || !frame.IsValidFrameLayout())
        {
            return ContentClassificationResult.CreateUncertain(
                frame?.Sequence ?? 0,
                frame?.ProcessId ?? 0,
                ClassificationAbstentionReason.InvalidFrame,
                "Captured frame layout is invalid.");
        }

        if (frame.Quality == CaptureFrameQuality.ProtectedByDisplayAffinity)
        {
            return ContentClassificationResult.CreateUncertain(
                frame.Sequence,
                frame.ProcessId,
                ClassificationAbstentionReason.ProtectedWindow,
                "Window is protected by display affinity.");
        }

        if (frame.Quality is CaptureFrameQuality.LikelyDarkOrBlank or CaptureFrameQuality.LikelyTransparentOrEmpty)
        {
            return ContentClassificationResult.CreateUncertain(
                frame.Sequence,
                frame.ProcessId,
                ClassificationAbstentionReason.LikelyBlankOrTransparent,
                $"Frame quality hint: {frame.Quality}.");
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return ContentClassificationResult.CreateUncertain(
                    frame.Sequence,
                    frame.ProcessId,
                    ClassificationAbstentionReason.ModelUnavailable,
                    "Classifier has been disposed.");
            }

            if (!EnsureLoadedLocked(out var abstentionReason, out var diagnostic))
            {
                return ContentClassificationResult.CreateUncertain(
                    frame.Sequence,
                    frame.ProcessId,
                    abstentionReason,
                    diagnostic);
            }

            var session = _session!;
            var inputBuffer = _inputBuffer!;
            var stopwatch = Stopwatch.StartNew();

            try
            {
                PreprocessBgraToNchw(
                    frame.Pixels.Span,
                    frame.Width,
                    frame.Height,
                    frame.Stride,
                    inputBuffer);

                var inputTensor = new DenseTensor<float>(inputBuffer, _inputDimensions);
                var inputValue = NamedOnnxValue.CreateFromTensor(_inputName, inputTensor);

                using var results = session.Run(new[] { inputValue });
                var outputValue = results.FirstOrDefault(item =>
                                      string.Equals(item.Name, _outputName, StringComparison.Ordinal))
                                  ?? results.FirstOrDefault();

                if (outputValue is null)
                {
                    stopwatch.Stop();
                    return ContentClassificationResult.CreateUncertain(
                        frame.Sequence,
                        frame.ProcessId,
                        ClassificationAbstentionReason.ModelError,
                        "ONNX model returned no output tensor.",
                        stopwatch.Elapsed);
                }

                var outputTensor = outputValue.AsTensor<float>();
                if (outputTensor.Length < 2)
                {
                    stopwatch.Stop();
                    return ContentClassificationResult.CreateUncertain(
                        frame.Sequence,
                        frame.ProcessId,
                        ClassificationAbstentionReason.ModelError,
                        "ONNX model output tensor contains fewer than 2 class logits.",
                        stopwatch.Elapsed);
                }

                var logits = outputTensor.ToArray();
                stopwatch.Stop();

                return BuildResultFromLogits(
                    logits[0],
                    logits[1],
                    frame.Sequence,
                    frame.ProcessId,
                    stopwatch.Elapsed);
            }
            catch (Exception ex) when (
                ex is not OutOfMemoryException and not AccessViolationException)
            {
                stopwatch.Stop();
                SetStateLocked(AiEngineState.Error, $"{ex.GetType().Name}: {ex.Message}");
                _nextLoadAttemptUtc = DateTimeOffset.UtcNow.AddSeconds(LoadErrorRetryIntervalSeconds);
                ReleaseSessionResourcesLocked();
                Trace.WriteLine($"Aegis local AI inference error: {ex.GetType().Name}: {ex.Message}");

                return ContentClassificationResult.CreateUncertain(
                    frame.Sequence,
                    frame.ProcessId,
                    ClassificationAbstentionReason.ModelError,
                    "Local inference failed.",
                    stopwatch.Elapsed);
            }
            finally
            {
                Array.Clear(inputBuffer, 0, inputBuffer.Length);
            }
        }
    }

    public void UnloadModel(string reason)
    {
        lock (_sync)
        {
            if (_session is null && _inputBuffer is null)
                return;

            ReleaseSessionResourcesLocked();
            if (!_disposed && _state == AiEngineState.Ready)
            {
                SetStateLocked(AiEngineState.Unloaded, reason);
                Trace.WriteLine($"Aegis local AI model unloaded: {reason}");
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            ReleaseSessionResourcesLocked();
            SetStateLocked(AiEngineState.Unloaded, "Disposed");
        }
    }

    private bool EnsureLoadedLocked(
        out ClassificationAbstentionReason abstentionReason,
        out string? diagnostic)
    {
        if (_session is not null && _inputBuffer is not null)
        {
            abstentionReason = ClassificationAbstentionReason.None;
            diagnostic = null;
            return true;
        }

        var now = DateTimeOffset.UtcNow;
        if (now < _nextLoadAttemptUtc)
        {
            abstentionReason = _state == AiEngineState.ModelMissing
                ? ClassificationAbstentionReason.ModelUnavailable
                : ClassificationAbstentionReason.ModelError;
            diagnostic = _lastDiagnostic;
            return false;
        }

        var modelPath = AiModelLocations.ResolveModelPath();
        if (modelPath is null)
        {
            SetStateLocked(
                AiEngineState.ModelMissing,
                $"Local model file not found ({AiModelLocations.DefaultModelFileName}).");
            _nextLoadAttemptUtc = now.AddSeconds(MissingModelRetryIntervalSeconds);
            abstentionReason = ClassificationAbstentionReason.ModelUnavailable;
            diagnostic = _lastDiagnostic;
            return false;
        }

        InferenceSession? candidate = null;
        try
        {
            SetStateLocked(AiEngineState.Loading, "Loading local ONNX model.");

            var intraOpThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 2);
            using var options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                IntraOpNumThreads = intraOpThreads,
                InterOpNumThreads = 1,
                EnableMemoryPattern = true,
                EnableCpuMemArena = true
            };

            candidate = new InferenceSession(modelPath, options);
            if (!TryValidateMetadata(
                    candidate,
                    out var inputName,
                    out var outputName,
                    out var validationError))
            {
                candidate.Dispose();
                candidate = null;
                SetStateLocked(AiEngineState.Error, validationError);
                _nextLoadAttemptUtc = now.AddSeconds(LoadErrorRetryIntervalSeconds);
                abstentionReason = ClassificationAbstentionReason.ModelError;
                diagnostic = validationError;
                return false;
            }

            _session = candidate;
            candidate = null;
            _inputBuffer = new float[TensorElementCount];
            _inputName = inputName;
            _outputName = outputName;
            _nextLoadAttemptUtc = DateTimeOffset.MinValue;
            SetStateLocked(AiEngineState.Ready, $"Model ready (CPU, {intraOpThreads} thread(s)).");
            Trace.WriteLine(
                $"Aegis local AI model loaded: {Path.GetFileName(modelPath)}, input={_inputName}, output={_outputName}, threads={intraOpThreads}.");

            abstentionReason = ClassificationAbstentionReason.None;
            diagnostic = null;
            return true;
        }
        catch (Exception ex) when (
            ex is not OutOfMemoryException and not AccessViolationException)
        {
            candidate?.Dispose();
            ReleaseSessionResourcesLocked();
            var error = $"Failed to load local ONNX model: {ex.GetType().Name}: {ex.Message}";
            SetStateLocked(AiEngineState.Error, error);
            _nextLoadAttemptUtc = now.AddSeconds(LoadErrorRetryIntervalSeconds);
            Trace.WriteLine($"Aegis {error}");
            abstentionReason = ClassificationAbstentionReason.ModelError;
            diagnostic = error;
            return false;
        }
    }

    private static bool TryValidateMetadata(
        InferenceSession session,
        out string inputName,
        out string outputName,
        out string? error)
    {
        inputName = PreferredInputName;
        outputName = PreferredOutputName;
        error = null;

        if (session.InputMetadata.Count == 0)
        {
            error = "ONNX model defines no inputs.";
            return false;
        }

        if (session.OutputMetadata.Count == 0)
        {
            error = "ONNX model defines no outputs.";
            return false;
        }

        inputName = session.InputMetadata.ContainsKey(PreferredInputName)
            ? PreferredInputName
            : session.InputMetadata.Keys.First();

        var inputMeta = session.InputMetadata[inputName];
        if (inputMeta.ElementType != typeof(float))
        {
            error = $"Unsupported ONNX input element type: {inputMeta.ElementType.Name}.";
            return false;
        }

        var dims = inputMeta.Dimensions;
        if (dims.Length != 4 ||
            !IsDimensionCompatible(dims[0], 1) ||
            !IsDimensionCompatible(dims[1], ChannelCount) ||
            !IsDimensionCompatible(dims[2], ModelInputSize) ||
            !IsDimensionCompatible(dims[3], ModelInputSize))
        {
            error = $"Unsupported ONNX input shape: [{string.Join(", ", dims)}]. Expected [1, 3, 224, 224].";
            return false;
        }

        outputName = session.OutputMetadata.ContainsKey(PreferredOutputName)
            ? PreferredOutputName
            : session.OutputMetadata.Keys.First();

        var outputMeta = session.OutputMetadata[outputName];
        if (outputMeta.ElementType != typeof(float))
        {
            error = $"Unsupported ONNX output element type: {outputMeta.ElementType.Name}.";
            return false;
        }

        var outDims = outputMeta.Dimensions;
        if (outDims.Length != 2 ||
            !IsDimensionCompatible(outDims[0], 1) ||
            !IsDimensionCompatible(outDims[1], 2))
        {
            error = $"Unsupported ONNX output shape: [{string.Join(", ", outDims)}]. Expected [1, 2].";
            return false;
        }

        return true;
    }

    private static bool IsDimensionCompatible(int actual, int expected) =>
        actual < 0 || actual == expected;

    private static ContentClassificationResult BuildResultFromLogits(
        float normalLogit,
        float adultLogit,
        long frameSequence,
        int processId,
        TimeSpan inferenceDuration)
    {
        if (!float.IsFinite(normalLogit) || !float.IsFinite(adultLogit))
        {
            return ContentClassificationResult.CreateUncertain(
                frameSequence,
                processId,
                ClassificationAbstentionReason.ModelError,
                "Model produced non-finite logits.",
                inferenceDuration);
        }

        var maxLogit = MathF.Max(normalLogit, adultLogit);
        var expNormal = Math.Exp(normalLogit - maxLogit);
        var expAdult = Math.Exp(adultLogit - maxLogit);
        var sum = expNormal + expAdult;

        if (!double.IsFinite(sum) || sum <= 0d)
        {
            return ContentClassificationResult.CreateUncertain(
                frameSequence,
                processId,
                ClassificationAbstentionReason.ModelError,
                "Softmax normalization failed.",
                inferenceDuration);
        }

        var nonAdultProbability = ContentClassificationResult.ClampProbability(expNormal / sum);
        var adultProbability = ContentClassificationResult.ClampProbability(expAdult / sum);
        var confidence = Math.Max(adultProbability, nonAdultProbability);
        var margin = Math.Abs(adultProbability - nonAdultProbability);

        if (margin < MinimumConfidenceMargin)
        {
            return ContentClassificationResult.CreateUncertain(
                frameSequence,
                processId,
                ClassificationAbstentionReason.LowConfidenceMargin,
                "Class probabilities are too close to call.",
                inferenceDuration,
                adultProbability,
                nonAdultProbability);
        }

        var label = adultProbability > nonAdultProbability
            ? ContentClassificationLabel.Adult
            : ContentClassificationLabel.NonAdult;

        return new ContentClassificationResult(
            label,
            confidence,
            adultProbability,
            nonAdultProbability,
            frameSequence,
            processId,
            DateTimeOffset.UtcNow,
            inferenceDuration);
    }

    private static void PreprocessBgraToNchw(
        ReadOnlySpan<byte> bgra,
        int sourceWidth,
        int sourceHeight,
        int sourceStride,
        float[] destination)
    {
        var scaleX = sourceWidth / (float)ModelInputSize;
        var scaleY = sourceHeight / (float)ModelInputSize;
        var maxX = sourceWidth - 1;
        var maxY = sourceHeight - 1;

        for (var y = 0; y < ModelInputSize; y++)
        {
            var srcY = Math.Clamp((y + 0.5f) * scaleY - 0.5f, 0f, maxY);
            var y0 = (int)MathF.Floor(srcY);
            var y1 = Math.Min(y0 + 1, maxY);
            var fy = srcY - y0;
            var invFy = 1f - fy;

            var row0Offset = y0 * sourceStride;
            var row1Offset = y1 * sourceStride;
            var destRowOffset = y * ModelInputSize;

            for (var x = 0; x < ModelInputSize; x++)
            {
                var srcX = Math.Clamp((x + 0.5f) * scaleX - 0.5f, 0f, maxX);
                var x0 = (int)MathF.Floor(srcX);
                var x1 = Math.Min(x0 + 1, maxX);
                var fx = srcX - x0;
                var invFx = 1f - fx;

                var p00 = row0Offset + x0 * 4;
                var p10 = row0Offset + x1 * 4;
                var p01 = row1Offset + x0 * 4;
                var p11 = row1Offset + x1 * 4;

                var w00 = invFx * invFy;
                var w10 = fx * invFy;
                var w01 = invFx * fy;
                var w11 = fx * fy;

                var b = w00 * bgra[p00] + w10 * bgra[p10] + w01 * bgra[p01] + w11 * bgra[p11];
                var g = w00 * bgra[p00 + 1] + w10 * bgra[p10 + 1] + w01 * bgra[p01 + 1] + w11 * bgra[p11 + 1];
                var r = w00 * bgra[p00 + 2] + w10 * bgra[p10 + 2] + w01 * bgra[p01 + 2] + w11 * bgra[p11 + 2];

                var index = destRowOffset + x;
                destination[index] = r * ByteToSignedUnitScale - 1f;
                destination[PlaneSize + index] = g * ByteToSignedUnitScale - 1f;
                destination[PlaneSize * 2 + index] = b * ByteToSignedUnitScale - 1f;
            }
        }
    }

    private void ReleaseSessionResourcesLocked()
    {
        if (_inputBuffer is not null)
        {
            Array.Clear(_inputBuffer, 0, _inputBuffer.Length);
            _inputBuffer = null;
        }

        _session?.Dispose();
        _session = null;
    }

    private void SetStateLocked(AiEngineState state, string? diagnostic)
    {
        _state = state;
        _lastDiagnostic = diagnostic;
    }
}