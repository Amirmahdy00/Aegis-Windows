using System.Security.Cryptography;
using System.Text.Json;
using Aegis.Capture;
using Aegis.Inference;
using Aegis.SharedContracts;
using Xunit;

namespace Aegis.UnitTests;

public sealed class OnnxContentClassifierTests
{
    private static CapturedFrame CreateFrame()
    {
        var now = DateTimeOffset.UtcNow;
        var instance = new ProcessInstanceId(1, now, @"C:\APP\TEST.EXE");
        var meta = new FrameMetadata(Guid.NewGuid(), 1, instance, now, 2, 2, CaptureSurfaceState.Inspectable);
        return new CapturedFrame(meta, new byte[2 * 2 * 4]);
    }

    [Fact]
    public async Task MissingManifest_FailsClosedAndDisposesFrame()
    {
        using var classifier = new OnnxContentClassifier(null);
        var frame = CreateFrame();

        var score = await classifier.ClassifyAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.False(classifier.IsModelReady);
        Assert.Equal(ClassifierStatus.ModelUnavailable, score.Status);
        Assert.True(frame.IsDisposed);
    }

    [Fact]
    public async Task UnapprovedOrBadHashManifest_FailsClosed()
    {
        var tempModel = Path.Combine(Path.GetTempPath(), $"aegis-fake-{Guid.NewGuid():N}.onnx");
        try
        {
            byte[] bytes = [1, 2, 3, 4];
            File.WriteAllBytes(tempModel, bytes);
            var validHash = Convert.ToHexString(SHA256.HashData(bytes));

            using var unapproved = new OnnxContentClassifier(new ModelManifest(tempModel, validHash, 2, 2, ["safe", "adult"], "MIT", "test", false));
            Assert.False(unapproved.IsModelReady);
            Assert.Equal("model_not_approved_fail_closed", unapproved.Verification.ReasonCode);

            using var badHash = new OnnxContentClassifier(new ModelManifest(tempModel, "DEAD", 2, 2, ["safe", "adult"], "MIT", "test", true));
            Assert.False(badHash.IsModelReady);
            Assert.Equal("model_hash_mismatch_fail_closed", badHash.Verification.ReasonCode);

            var frame = CreateFrame();
            var score = await badHash.ClassifyAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None);
            Assert.Equal(ClassifierStatus.ModelUnavailable, score.Status);
            Assert.True(frame.IsDisposed);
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
    public void OpenNsfwLiteTemplateManifest_DeserializesCleanly_AndFailsClosedWhileUnpinned()
    {
        var json = """
        {
          "modelPath": "open_nsfw.onnx",
          "expectedSha256": "COMPUTE_AND_PIN_AFTER_DOWNLOAD",
          "inputWidth": 224,
          "inputHeight": 224,
          "labels": ["sfw", "nsfw"],
          "license": "BSD-2-Clause (model weights, Yahoo Inc. 2016); MIT (ONNX packaging)",
          "provenance": "Yahoo Open-NSFW via bhky/opennsfw2 / Robinbinu/yahoo-open-nsfw-onnx",
          "isApproved": false,
          "normalization": "CaffeBgrMean",
          "layout": "Nhwc",
          "applySoftmax": false,
          "positiveLabelIndex": 1,
          "resizeBeforeCropSize": 256
        }
        """;

        var manifest = JsonSerializer.Deserialize<ModelManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(manifest);
        Assert.Equal("CaffeBgrMean", manifest!.Normalization);
        Assert.Equal("Nhwc", manifest.Layout);
        Assert.False(manifest.ApplySoftmax);
        Assert.Equal(1, manifest.PositiveLabelIndex);
        Assert.Equal(256, manifest.ResizeBeforeCropSize);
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
