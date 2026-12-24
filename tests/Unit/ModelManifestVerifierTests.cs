using System.Security.Cryptography;
using Aegis.Inference;
using Xunit;

namespace Aegis.UnitTests;

public sealed class ModelManifestVerifierTests
{
    private static string CreateTempModelFile(byte[] content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegis-model-{Guid.NewGuid():N}.onnx");
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public void MissingFile_FailsClosed()
    {
        var manifest = new ModelManifest(
            ModelPath: Path.Combine(Path.GetTempPath(), "does-not-exist-12345.onnx"),
            ExpectedSha256: "ABC",
            InputWidth: 224,
            InputHeight: 224,
            Labels: ["safe", "adult"],
            License: "Apache-2.0",
            Provenance: "internal-test",
            IsApproved: true);

        var result = ModelManifestVerifier.Verify(manifest);
        Assert.False(result.IsVerified);
        Assert.Equal("model_file_missing_fail_closed", result.ReasonCode);
    }

    [Fact]
    public void UnapprovedManifest_FailsClosed()
    {
        var path = CreateTempModelFile([1, 2, 3]);
        try
        {
            var hash = Convert.ToHexString(SHA256.HashData([1, 2, 3]));
            var manifest = new ModelManifest(path, hash, 224, 224, ["safe", "adult"], "MIT", "test", IsApproved: false);

            var result = ModelManifestVerifier.Verify(manifest);
            Assert.False(result.IsVerified);
            Assert.Equal("model_not_approved_fail_closed", result.ReasonCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingLicenseOrProvenance_FailsClosed()
    {
        var path = CreateTempModelFile([1, 2, 3]);
        try
        {
            var hash = Convert.ToHexString(SHA256.HashData([1, 2, 3]));
            var noLicense = new ModelManifest(path, hash, 224, 224, ["safe"], "", "test", true);
            var noProv = new ModelManifest(path, hash, 224, 224, ["safe"], "MIT", "", true);

            Assert.Equal("model_license_missing_fail_closed", ModelManifestVerifier.Verify(noLicense).ReasonCode);
            Assert.Equal("model_provenance_missing_fail_closed", ModelManifestVerifier.Verify(noProv).ReasonCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HashMismatch_AndValidMatch_BehaveProperly()
    {
        byte[] bytes = [10, 20, 30, 40];
        var path = CreateTempModelFile(bytes);
        try
        {
            var expectedHash = Convert.ToHexString(SHA256.HashData(bytes));
            var bad = new ModelManifest(path, "0000", 224, 224, ["safe", "adult"], "Apache-2.0", "verified-src", true);
            var good = bad with { ExpectedSha256 = expectedHash.ToLowerInvariant() };

            var badResult = ModelManifestVerifier.Verify(bad);
            Assert.False(badResult.IsVerified);
            Assert.Equal("model_hash_mismatch_fail_closed", badResult.ReasonCode);

            var goodResult = ModelManifestVerifier.Verify(good);
            Assert.True(goodResult.IsVerified);
            Assert.Equal("model_verified", goodResult.ReasonCode);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RelativeModelPath_ResolvesAgainstManifestDirectory_AndStillFailsClosedOnBadHash()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"aegis-bundle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fileName = "falconsai-nsfw-uint8.onnx";
            byte[] bytes = [5, 6, 7, 8];
            var fullPath = Path.Combine(tempDir, fileName);
            File.WriteAllBytes(fullPath, bytes);
            var expectedHash = Convert.ToHexString(SHA256.HashData(bytes));

            var good = new ModelManifest(fileName, expectedHash, 224, 224, ["normal", "nsfw"], "Apache-2.0", "Falconsai", true);
            var ok = ModelManifestVerifier.Verify(good, tempDir);
            Assert.True(ok.IsVerified);
            Assert.Equal(Path.GetFullPath(fullPath), ok.ResolvedModelPath);

            var bad = good with { ExpectedSha256 = "DEADBEEF" };
            var failed = ModelManifestVerifier.Verify(bad, tempDir);
            Assert.False(failed.IsVerified);
            Assert.Equal("model_hash_mismatch_fail_closed", failed.ReasonCode);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
