using System.Security.Cryptography;
using System.Text.Json;
using Aegis.Capture;
using Aegis.Inference;
using Aegis.SharedContracts;
using Xunit;

namespace Aegis.UnitTests;

public sealed class OnnxContentClassifierTests
{
    private static CapturedFrame CreateFrame(int width = 8, int height = 8)
    {
        var proc = new ProcessInstanceId(100, DateTimeOffset.UtcNow, @"C:\APP\TEST.EXE");
        var meta = new FrameMetadata(Guid.NewGuid(), 1, proc, DateTimeOffset.UtcNow, width, height, CaptureSurfaceState.Inspectable);
        return new CapturedFrame(meta, new byte[width * height * 4]);
    }

    [Fact]
    public async Task MissingManifest_FailsClosed_AndDisposesFrame()
    {
        using var classifier = new OnnxContentClassifier(manifest: null);
        Assert.False(classifier.IsModelReady);

        var frame = CreateFrame();
        var score = await classifier.ClassifyAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(ClassifierStatus.ModelUnavailable, score.Status);
        Assert.Equal(0.0, score.ConfidenceScore);
        Assert.Equal("manifest_missing_fail_closed", score.OpaqueErrorCode);
    }

    [Fact]
    public async Task UnapprovedOrBadHashManifest_FailsClosed()
    {
        var tempModel = Path.Combine(Path.GetTempPath(), $"aegis-onnx-test-{Guid.NewGuid():N}.onnx");
        File.WriteAllBytes(tempModel, [1, 2, 3, 4]);
        try
        {
            var goodHash = Convert.ToHexString(SHA256.HashData([1, 2, 3, 4]));
            var unapproved = new ModelManifest(tempModel, goodHash, 8, 8, ["safe", "adult"], "MIT", "test", IsApproved: false);
            using var c1 = new OnnxContentClassifier(unapproved);
            Assert.False(c1.IsModelReady);
            Assert.Equal("model_not_approved_fail_closed", c1.Verification.ReasonCode);

            var badHash = unapproved with { IsApproved = true, ExpectedSha256 = "DEAD" };
            using var c2 = new OnnxContentClassifier(badHash);
            Assert.False(c2.IsModelReady);
            Assert.Equal("model_hash_mismatch_fail_closed", c2.Verification.ReasonCode);

            var frame = CreateFrame();
            var score = await c2.ClassifyAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None);
            Assert.Equal(ClassifierStatus.ModelUnavailable, score.Status);
        }
        finally
        {
            if (File.Exists(tempModel)) File.Delete(tempModel);
        }
    }

    [Fact]
    public void Softmax_EqualLogits_ReturnsHalf_AndHandlesLargeLogitsWithoutOverflow()
    {
        var equal = OnnxContentClassifier.Softmax([2.0f, 2.0f]);
        Assert.Equal(0.5f, equal[0], 4);
        Assert.Equal(0.5f, equal[1], 4);

        var large = OnnxContentClassifier.Softmax([1000.0f, 1002.0f]);
        Assert.True(float.IsFinite(large[0]) && float.IsFinite(large[1]));
        Assert.True(large[1] > large[0]);
        Assert.Equal(1.0f, large[0] + large[1], 4);
    }

    [Fact]
    public void YoloV8_StandardShape_ParsesExposedClassScore_AndIgnoresFaceAndCoveredAt099()
    {
        const int numClasses = 18;
        const int numBoxes = 2100;
        var output = new float[(4 + numClasses) * numBoxes];
        int[] dims = [1, 4 + numClasses, numBoxes];

        // Box 0: FACE_FEMALE (index 1) at 0.99 — MUST be ignored.
        output[0 * numBoxes + 0] = 100f;
        output[1 * numBoxes + 0] = 100f;
        output[2 * numBoxes + 0] = 50f;
        output[3 * numBoxes + 0] = 50f;
        output[(4 + 1) * numBoxes + 0] = 0.99f;

        // Box 1: FEMALE_BREAST_COVERED (index 16) at 0.99 — MUST be ignored.
        output[0 * numBoxes + 1] = 150f;
        output[1 * numBoxes + 1] = 150f;
        output[2 * numBoxes + 1] = 40f;
        output[3 * numBoxes + 1] = 40f;
        output[(4 + 16) * numBoxes + 1] = 0.99f;

        var targets = YoloV8PostProcessor.DefaultExposedTargetIndices.ToHashSet();

        // With only FACE_FEMALE and COVERED detected at 0.99, safe score must be 0.0.
        var safeScore = YoloV8PostProcessor.ComputeMaxTargetScore(output, dims, numClasses, targets);
        Assert.Equal(0.0, safeScore);

        // Box 2: FEMALE_GENITALIA_EXPOSED (index 4) at 0.82 — MUST be reported.
        output[0 * numBoxes + 2] = 200f;
        output[1 * numBoxes + 2] = 200f;
        output[2 * numBoxes + 2] = 60f;
        output[3 * numBoxes + 2] = 60f;
        output[(4 + 4) * numBoxes + 2] = 0.82f;

        var flaggedScore = YoloV8PostProcessor.ComputeMaxTargetScore(output, dims, numClasses, targets);
        Assert.Equal(0.82, flaggedScore, 3);
    }

    [Fact]
    public void YoloV8_TransposedShape_AndNmsDeduplication_WorkCorrectly()
    {
        const int numClasses = 18;
        const int channels = 4 + numClasses;
        const int numBoxes = 3;
        var output = new float[numBoxes * channels];
        int[] dims = [1, numBoxes, channels];

        // Box 0: FEMALE_BREAST_EXPOSED (index 3) at 0.91
        output[0 * channels + 0] = 100f;
        output[0 * channels + 1] = 100f;
        output[0 * channels + 2] = 40f;
        output[0 * channels + 3] = 40f;
        output[0 * channels + 4 + 3] = 0.91f;

        // Box 1: heavily overlapping FEMALE_BREAST_EXPOSED (index 3) at 0.70 -> suppressed by NMS
        output[1 * channels + 0] = 102f;
        output[1 * channels + 1] = 101f;
        output[1 * channels + 2] = 40f;
        output[1 * channels + 3] = 40f;
        output[1 * channels + 4 + 3] = 0.70f;

        // Box 2: non-overlapping BUTTOCKS_EXPOSED (index 2) at 0.65 -> kept
        output[2 * channels + 0] = 260f;
        output[2 * channels + 1] = 260f;
        output[2 * channels + 2] = 30f;
        output[2 * channels + 3] = 30f;
        output[2 * channels + 4 + 2] = 0.65f;

        var targets = YoloV8PostProcessor.DefaultExposedTargetIndices.ToHashSet();
        var detections = YoloV8PostProcessor.Detect(
            output, dims, numClasses, YoloV8PostProcessor.NudeNetV3Labels, targets, confidenceThreshold: 0.25f, iouThreshold: 0.45f);

        Assert.Equal(2, detections.Count);
        Assert.Equal("FEMALE_BREAST_EXPOSED", detections[0].Label);
        Assert.Equal(0.91f, detections[0].Score, 3);
        Assert.Equal("BUTTOCKS_EXPOSED", detections[1].Label);
        Assert.Equal(0.65f, detections[1].Score, 3);
    }

    [Fact]
    public void NudeNetV3TemplateManifest_DeserializesCleanly_AndFailsClosedWhileUnpinned()
    {
        var json = """
        {
          "modelPath": "320n.onnx",
          "expectedSha256": "COMPUTE_AND_PIN_AFTER_DOWNLOAD",
          "inputWidth": 320,
          "inputHeight": 320,
          "labels": [
            "FEMALE_GENITALIA_COVERED",
            "FACE_FEMALE",
            "BUTTOCKS_EXPOSED",
            "FEMALE_BREAST_EXPOSED",
            "FEMALE_GENITALIA_EXPOSED",
            "MALE_BREAST_EXPOSED",
            "ANUS_EXPOSED",
            "FEET_EXPOSED",
            "BELLY_COVERED",
            "FEET_COVERED",
            "ARMPITS_COVERED",
            "ARMPITS_EXPOSED",
            "FACE_MALE",
            "BELLY_EXPOSED",
            "MALE_GENITALIA_EXPOSED",
            "ANUS_COVERED",
            "FEMALE_BREAST_COVERED",
            "BUTTOCKS_COVERED"
          ],
          "targetLabelIndices": [2, 3, 4, 6, 14],
          "detectionConfidenceThreshold": 0.25,
          "nmsIouThreshold": 0.45,
          "license": "AGPL-3.0",
          "provenance": "notAI-tech/NudeNet v3 YOLOv8n",
          "isApproved": false,
          "normalization": "ZeroToOne",
          "layout": "Nchw",
          "resizeMode": "Letterbox",
          "outputFormat": "YoloV8",
          "applySoftmax": false,
          "positiveLabelIndex": 4
        }
        """;

        var manifest = JsonSerializer.Deserialize<ModelManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(manifest);
        Assert.Equal(18, manifest!.Labels.Count);
        Assert.Equal("Letterbox", manifest.ResizeMode);
        Assert.Equal("YoloV8", manifest.OutputFormat);
        Assert.Equal([2, 3, 4, 6, 14], manifest.TargetLabelIndices);
        Assert.False(manifest.IsApproved);

        var verification = ModelManifestVerifier.Verify(manifest);
        Assert.False(verification.IsVerified);
        Assert.Equal("model_not_approved_fail_closed", verification.ReasonCode);
    }

    [Fact]
    public void FalconsaiTemplateManifest_DeserializesCleanly_AndFailsClosedWhileUnpinned()
    {
        var json = """
        {
          "modelPath": "falconsai-nsfw-uint8.onnx",
          "expectedSha256": "COMPUTE_AND_PIN_AFTER_DOWNLOAD",
          "inputWidth": 224,
          "inputHeight": 224,
          "labels": ["normal", "nsfw"],
          "license": "Apache-2.0",
          "provenance": "Falconsai/nsfw_image_detection exported via onnx-community/nsfw_image_detection-ONNX (onnx/model_uint8.onnx)",
          "isApproved": false,
          "normalization": "MinusOneToOne",
          "layout": "Nchw",
          "applySoftmax": true,
          "positiveLabelIndex": 1
        }
        """;

        var manifest = JsonSerializer.Deserialize<ModelManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(manifest);
        Assert.Equal("MinusOneToOne", manifest!.Normalization);
        Assert.True(manifest.ApplySoftmax);
        Assert.Equal(1, manifest.PositiveLabelIndex);
        Assert.False(manifest.IsApproved);

        var verification = ModelManifestVerifier.Verify(manifest);
        Assert.False(verification.IsVerified);
        Assert.Equal("model_not_approved_fail_closed", verification.ReasonCode);
    }
}
