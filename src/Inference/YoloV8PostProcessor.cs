namespace Aegis.Inference;

public sealed record YoloDetection(
    int ClassId,
    string Label,
    float Score,
    float X1,
    float Y1,
    float X2,
    float Y2);

/// <summary>
/// Lightweight, zero-dependency YOLOv8 object-detection post-processor for NudeNet v3 (320n.onnx).
/// Parses [1, 4 + numClasses, numBoxes] (e.g. [1, 22, 2100]) and defensively supports transposed
/// [1, numBoxes, 4 + numClasses] ([1, 2100, 22]). Filters strictly to configured target classes,
/// applies per-class NMS, and returns the highest surviving confidence score.
/// </summary>
public static class YoloV8PostProcessor
{
    public const int BoxAttributeCount = 4; // cx, cy, w, h

    /// <summary>
    /// Exact 18-class output order from upstream notAI-tech/NudeNet (nudenet/nudenet.py __labels).
    /// </summary>
    public static readonly string[] NudeNetV3Labels =
    [
        "FEMALE_GENITALIA_COVERED", // 0
        "FACE_FEMALE",              // 1
        "BUTTOCKS_EXPOSED",         // 2 (default target)
        "FEMALE_BREAST_EXPOSED",    // 3 (default target)
        "FEMALE_GENITALIA_EXPOSED", // 4 (default target)
        "MALE_BREAST_EXPOSED",      // 5
        "ANUS_EXPOSED",             // 6 (default target)
        "FEET_EXPOSED",             // 7
        "BELLY_COVERED",            // 8
        "FEET_COVERED",             // 9
        "ARMPITS_COVERED",          // 10
        "ARMPITS_EXPOSED",          // 11
        "FACE_MALE",                // 12
        "BELLY_EXPOSED",            // 13
        "MALE_GENITALIA_EXPOSED",   // 14 (default target)
        "ANUS_COVERED",             // 15
        "FEMALE_BREAST_COVERED",    // 16
        "BUTTOCKS_COVERED"          // 17
    ];

    /// <summary>
    /// Conservative default explicit EXPOSED target class indices to minimize false positives.
    /// Excludes FACE_*, FEET_*, ARMPITS_*, BELLY_EXPOSED, MALE_BREAST_EXPOSED, and all *_COVERED classes.
    /// </summary>
    public static readonly int[] DefaultExposedTargetIndices = [2, 3, 4, 6, 14];

    public static double ComputeMaxTargetScore(
        ReadOnlySpan<float> output,
        ReadOnlySpan<int> dimensions,
        int numClasses,
        IReadOnlySet<int> targetClassIndices,
        float confidenceThreshold = 0.25f,
        float iouThreshold = 0.45f)
    {
        if (targetClassIndices is null || targetClassIndices.Count == 0)
            return 0.0;

        var detections = Detect(
            output,
            dimensions,
            numClasses,
            labels: null,
            targetClassIndices,
            confidenceThreshold,
            iouThreshold);

        var maxScore = 0.0f;
        for (var i = 0; i < detections.Count; i++)
        {
            if (detections[i].Score > maxScore)
                maxScore = detections[i].Score;
        }

        return double.IsFinite(maxScore) ? Math.Clamp(maxScore, 0.0, 1.0) : 0.0;
    }

    public static IReadOnlyList<YoloDetection> Detect(
        ReadOnlySpan<float> output,
        ReadOnlySpan<int> dimensions,
        int numClasses,
        IReadOnlyList<string>? labels = null,
        IReadOnlySet<int>? targetClassIndices = null,
        float confidenceThreshold = 0.25f,
        float iouThreshold = 0.45f)
    {
        if (output.IsEmpty || numClasses <= 0)
            return Array.Empty<YoloDetection>();

        var expectedChannels = BoxAttributeCount + numClasses;
        int channels;
        int numBoxes;
        bool transposed;

        if (!TryResolveLayout(dimensions, expectedChannels, output.Length, out channels, out numBoxes, out transposed))
            return Array.Empty<YoloDetection>();

        var candidates = new List<YoloDetection>();
        for (var i = 0; i < numBoxes; i++)
        {
            var bestClass = -1;
            var bestScore = confidenceThreshold;

            for (var c = 0; c < numClasses; c++)
            {
                if (targetClassIndices is not null && !targetClassIndices.Contains(c))
                    continue;

                var score = ReadValue(output, transposed, channels, numBoxes, BoxAttributeCount + c, i);
                if (!float.IsFinite(score) || score < bestScore)
                    continue;

                bestScore = score;
                bestClass = c;
            }

            if (bestClass < 0)
                continue;

            var cx = ReadValue(output, transposed, channels, numBoxes, 0, i);
            var cy = ReadValue(output, transposed, channels, numBoxes, 1, i);
            var w = ReadValue(output, transposed, channels, numBoxes, 2, i);
            var h = ReadValue(output, transposed, channels, numBoxes, 3, i);

            if (!float.IsFinite(cx) || !float.IsFinite(cy) || !float.IsFinite(w) || !float.IsFinite(h))
                continue;

            var halfW = Math.Max(0.0f, w) * 0.5f;
            var halfH = Math.Max(0.0f, h) * 0.5f;
            var label = labels is not null && bestClass < labels.Count
                ? labels[bestClass]
                : bestClass.ToString();

            candidates.Add(new YoloDetection(
                bestClass,
                label,
                Math.Clamp(bestScore, 0.0f, 1.0f),
                cx - halfW,
                cy - halfH,
                cx + halfW,
                cy + halfH));
        }

        if (candidates.Count <= 1)
            return candidates;

        return ApplyClassAwareNms(candidates, iouThreshold);
    }

    private static bool TryResolveLayout(
        ReadOnlySpan<int> dimensions,
        int expectedChannels,
        int elementCount,
        out int channels,
        out int numBoxes,
        out bool transposed)
    {
        channels = 0;
        numBoxes = 0;
        transposed = false;

        int d1;
        int d2;
        if (dimensions.Length == 3 && dimensions[0] == 1)
        {
            d1 = dimensions[1];
            d2 = dimensions[2];
        }
        else if (dimensions.Length == 2)
        {
            d1 = dimensions[0];
            d2 = dimensions[1];
        }
        else
        {
            return false;
        }

        if (d1 <= 0 || d2 <= 0 || checked(d1 * d2) > elementCount)
            return false;

        if (d1 == expectedChannels)
        {
            channels = d1;
            numBoxes = d2;
            transposed = false;
            return true;
        }

        if (d2 == expectedChannels)
        {
            channels = d2;
            numBoxes = d1;
            transposed = true;
            return true;
        }

        return false;
    }

    private static float ReadValue(
        ReadOnlySpan<float> output,
        bool transposed,
        int channels,
        int numBoxes,
        int channelIndex,
        int boxIndex) =>
        transposed
            ? output[boxIndex * channels + channelIndex]
            : output[channelIndex * numBoxes + boxIndex];

    private static List<YoloDetection> ApplyClassAwareNms(List<YoloDetection> candidates, float iouThreshold)
    {
        candidates.Sort(static (a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<YoloDetection>(candidates.Count);

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var suppressed = false;

            for (var j = 0; j < kept.Count; j++)
            {
                var existing = kept[j];
                if (existing.ClassId == candidate.ClassId && ComputeIoU(existing, candidate) > iouThreshold)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
                kept.Add(candidate);
        }

        return kept;
    }

    public static float ComputeIoU(YoloDetection a, YoloDetection b)
    {
        var interX1 = Math.Max(a.X1, b.X1);
        var interY1 = Math.Max(a.Y1, b.Y1);
        var interX2 = Math.Min(a.X2, b.X2);
        var interY2 = Math.Min(a.Y2, b.Y2);

        var interW = Math.Max(0.0f, interX2 - interX1);
        var interH = Math.Max(0.0f, interY2 - interY1);
        var interArea = interW * interH;

        var areaA = Math.Max(0.0f, a.X2 - a.X1) * Math.Max(0.0f, a.Y2 - a.Y1);
        var areaB = Math.Max(0.0f, b.X2 - b.X1) * Math.Max(0.0f, b.Y2 - b.Y1);
        var unionArea = areaA + areaB - interArea;

        return unionArea <= 0.0f ? 0.0f : interArea / unionArea;
    }
}
