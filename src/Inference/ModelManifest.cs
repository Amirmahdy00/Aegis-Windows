using System.Security.Cryptography;

namespace Aegis.Inference;

/// <summary>
/// Provenance and integrity manifest for an approved local ONNX model.
/// No model weights are bundled in Git history.
/// </summary>
public sealed record ModelManifest(
    string ModelPath,
    string ExpectedSha256,
    int InputWidth,
    int InputHeight,
    IReadOnlyList<string> Labels,
    string License,
    string Provenance,
    bool IsApproved,
    string Normalization = "ZeroToOne",
    string Layout = "Nchw",
    bool ApplySoftmax = false,
    int PositiveLabelIndex = 1,
    string? DownloadUrl = null,
    int? ResizeBeforeCropSize = null,
    string ResizeMode = "Stretch",
    string OutputFormat = "Classification",
    int[]? TargetLabelIndices = null,
    float DetectionConfidenceThreshold = 0.25f,
    float NmsIouThreshold = 0.45f);

public sealed record ModelVerificationResult(
    bool IsVerified,
    string ReasonCode,
    string? ActualSha256 = null,
    string? ResolvedModelPath = null);

/// <summary>
/// Strict fail-closed verifier ensuring local model weights are approved, licensed,
/// attributed, present on disk, and match an exact pinned SHA-256 digest.
/// Supports resolving relative ModelPath entries against the manifest's directory.
/// </summary>
public static class ModelManifestVerifier
{
    public static string ResolveModelPath(string modelPath, string? manifestDirectory)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
            return string.Empty;

        if (!Path.IsPathRooted(modelPath) && !string.IsNullOrWhiteSpace(manifestDirectory))
            return Path.GetFullPath(Path.Combine(manifestDirectory, modelPath));

        return modelPath;
    }

    public static ModelVerificationResult Verify(ModelManifest? manifest, string? manifestDirectory = null)
    {
        if (manifest is null)
            return new ModelVerificationResult(false, "manifest_missing_fail_closed");

        if (!manifest.IsApproved)
            return new ModelVerificationResult(false, "model_not_approved_fail_closed");

        if (string.IsNullOrWhiteSpace(manifest.License))
            return new ModelVerificationResult(false, "model_license_missing_fail_closed");

        if (string.IsNullOrWhiteSpace(manifest.Provenance))
            return new ModelVerificationResult(false, "model_provenance_missing_fail_closed");

        if (manifest.InputWidth <= 0 || manifest.InputHeight <= 0)
            return new ModelVerificationResult(false, "model_dimensions_invalid_fail_closed");

        if (manifest.Labels is null || manifest.Labels.Count == 0)
            return new ModelVerificationResult(false, "model_labels_missing_fail_closed");

        if (string.IsNullOrWhiteSpace(manifest.ExpectedSha256))
            return new ModelVerificationResult(false, "model_expected_hash_missing_fail_closed");

        var resolvedPath = ResolveModelPath(manifest.ModelPath, manifestDirectory);
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
            return new ModelVerificationResult(false, "model_file_missing_fail_closed", ResolvedModelPath: resolvedPath);

        string actualHash;
        try
        {
            using var stream = File.OpenRead(resolvedPath);
            var digest = SHA256.HashData(stream);
            actualHash = Convert.ToHexString(digest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ModelVerificationResult(false, "model_read_error_fail_closed", ResolvedModelPath: resolvedPath);
        }

        var expected = manifest.ExpectedSha256.Trim();
        if (!string.Equals(actualHash, expected, StringComparison.OrdinalIgnoreCase))
            return new ModelVerificationResult(false, "model_hash_mismatch_fail_closed", actualHash, resolvedPath);

        return new ModelVerificationResult(true, "model_verified", actualHash, resolvedPath);
    }
}
