namespace Aegis.Core;

public enum ContentClassificationLabel
{
    Uncertain = 0,
    NonAdult = 1,
    Adult = 2
}

public enum AiEngineState
{
    Unloaded = 0,
    Loading = 1,
    Ready = 2,
    ModelMissing = 3,
    Error = 4
}

public enum ClassificationAbstentionReason
{
    None = 0,
    InvalidFrame = 1,
    ProtectedWindow = 2,
    LikelyBlankOrTransparent = 3,
    ModelUnavailable = 4,
    ModelError = 5,
    LowConfidenceMargin = 6
}

public sealed record ContentClassificationResult(
    ContentClassificationLabel Label,
    double Confidence,
    double AdultProbability,
    double NonAdultProbability,
    long FrameSequence,
    int ProcessId,
    DateTimeOffset EvaluatedAtUtc,
    TimeSpan InferenceDuration,
    ClassificationAbstentionReason AbstentionReason = ClassificationAbstentionReason.None,
    string? DiagnosticMessage = null)
{
    public static ContentClassificationResult CreateUncertain(
        long frameSequence,
        int processId,
        ClassificationAbstentionReason reason,
        string? diagnosticMessage = null,
        TimeSpan inferenceDuration = default,
        double adultProbability = 0,
        double nonAdultProbability = 0)
    {
        var safeAdult = ClampProbability(adultProbability);
        var safeNonAdult = ClampProbability(nonAdultProbability);
        var confidence = Math.Max(safeAdult, safeNonAdult);

        return new ContentClassificationResult(
            ContentClassificationLabel.Uncertain,
            confidence,
            safeAdult,
            safeNonAdult,
            frameSequence,
            processId,
            DateTimeOffset.UtcNow,
            inferenceDuration < TimeSpan.Zero ? TimeSpan.Zero : inferenceDuration,
            reason,
            string.IsNullOrWhiteSpace(diagnosticMessage) ? null : diagnosticMessage.Trim());
    }

    public static double ClampProbability(double value)
    {
        if (!double.IsFinite(value))
            return 0;

        return Math.Clamp(value, 0d, 1d);
    }
}

public static class AiModelLocations
{
    public const string DefaultModelFileName = "nsfw_image_detection.onnx";

    public static string UserModelPath => Path.Combine(
        AegisSettingsStore.SettingsDirectory,
        "models",
        DefaultModelFileName);

    public static string BundledModelPath => Path.Combine(
        AppContext.BaseDirectory,
        "models",
        DefaultModelFileName);

    public static string? ResolveModelPath()
    {
        if (File.Exists(UserModelPath))
            return UserModelPath;

        if (File.Exists(BundledModelPath))
            return BundledModelPath;

        return null;
    }
}