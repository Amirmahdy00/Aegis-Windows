using Aegis.SharedContracts;

namespace Aegis.Policy;

public sealed record TargetMatchResult(
    bool IsMatch,
    TargetPolicy? MatchedPolicy,
    string ReasonCode);

/// <summary>
/// Validates candidate process instances against explicitly user-selected TargetPolicy entries.
/// Rejects PID-only matching, path mismatches (including same-name lookalikes), PID reuse, and signer mismatches.
/// </summary>
public sealed class TargetRegistry
{
    private readonly Dictionary<string, TargetPolicy> _policiesById = new(StringComparer.OrdinalIgnoreCase);

    public void Register(TargetPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (string.IsNullOrWhiteSpace(policy.PolicyId))
            throw new ArgumentException("PolicyId is required.", nameof(policy));
        if (string.IsNullOrWhiteSpace(policy.NormalizedExecutablePath))
            throw new ArgumentException("NormalizedExecutablePath is required.", nameof(policy));

        var normalized = NormalizePath(policy.NormalizedExecutablePath);
        var normalizedSigner = string.IsNullOrWhiteSpace(policy.RequiredSignerThumbprint)
            ? null
            : policy.RequiredSignerThumbprint.Trim();

        _policiesById[policy.PolicyId] = policy with
        {
            NormalizedExecutablePath = normalized,
            RequiredSignerThumbprint = normalizedSigner
        };
    }

    public IReadOnlyCollection<TargetPolicy> GetAll() => _policiesById.Values.ToArray();

    public TargetMatchResult ValidateCandidate(ProcessInstanceId candidate, ProcessInstanceId? previouslyBound = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var candidatePath = NormalizePath(candidate.NormalizedPath);

        if (previouslyBound is not null)
        {
            var prevPath = NormalizePath(previouslyBound.NormalizedPath);
            if (previouslyBound.ProcessId == candidate.ProcessId &&
                previouslyBound.CreationTimeUtc != candidate.CreationTimeUtc)
            {
                return new TargetMatchResult(false, null, "pid_reuse_detected");
            }

            if (!string.Equals(prevPath, candidatePath, StringComparison.OrdinalIgnoreCase))
            {
                return new TargetMatchResult(false, null, "path_mismatch_against_bound");
            }
        }

        var pathMatches = _policiesById.Values
            .Where(p => p.Enabled && string.Equals(p.NormalizedExecutablePath, candidatePath, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (pathMatches.Length == 0)
            return new TargetMatchResult(false, null, "path_not_in_policy");

        string? lastFailureReason = null;
        foreach (var policy in pathMatches)
        {
            var requiredSigner = policy.RequiredSignerThumbprint?.Trim();
            if (!string.IsNullOrWhiteSpace(requiredSigner))
            {
                var actualSigner = candidate.SignerThumbprint?.Trim();
                if (string.IsNullOrWhiteSpace(actualSigner))
                {
                    lastFailureReason = "signer_missing";
                    continue;
                }

                if (!string.Equals(requiredSigner, actualSigner, StringComparison.OrdinalIgnoreCase))
                {
                    lastFailureReason = "signer_mismatch";
                    continue;
                }
            }

            return new TargetMatchResult(true, policy, "exact_policy_match");
        }

        return new TargetMatchResult(false, null, lastFailureReason ?? "policy_mismatch");
    }

    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        return path.Trim().Replace('/', '\\').TrimEnd('\\').ToUpperInvariant();
    }
}
