using System.Security.Cryptography;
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
}
