using System.Globalization;
using System.Net;
using System.Text;

namespace Aegis.Core;

public enum DomainPolicyAction
{
    Allow,
    Block
}

public sealed record DomainPolicyRule(
    string Domain,
    DomainPolicyAction Action,
    bool IncludeSubdomains = true,
    string? ApplicationPath = null,
    bool Enabled = true);

public sealed record DomainPolicyDecision(
    bool IsBlocked,
    string NormalizedHost,
    DomainPolicyRule? MatchedRule,
    string Reason);

public static class DomainPolicyRules
{
    public const int MaximumRules = 1000;

    public static DomainPolicyRule[] Normalize(IEnumerable<DomainPolicyRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var normalized = new List<DomainPolicyRule>();
        foreach (var rule in rules)
        {
            if (normalized.Count >= MaximumRules)
                throw new ArgumentException($"A domain policy can contain at most {MaximumRules} rules.", nameof(rules));

            if (rule is null)
                throw new ArgumentException("A domain policy cannot contain a null rule.", nameof(rules));

            if (!Enum.IsDefined(rule.Action))
                throw new ArgumentException("A domain policy rule has an unknown action.", nameof(rules));

            if (!DomainName.TryNormalize(rule.Domain, out var domain))
                throw new ArgumentException($"Invalid domain name: {rule.Domain}", nameof(rules));

            string? applicationPath = null;
            if (!string.IsNullOrWhiteSpace(rule.ApplicationPath))
            {
                if (!Path.IsPathFullyQualified(rule.ApplicationPath))
                    throw new ArgumentException("Application-scoped rules require an absolute executable path.", nameof(rules));

                applicationPath = Path.GetFullPath(rule.ApplicationPath);
                if (!applicationPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Application-scoped rules must target an executable path.", nameof(rules));
            }

            normalized.Add(rule with
            {
                Domain = domain,
                ApplicationPath = applicationPath
            });
        }

        return normalized
            .GroupBy(rule => $"{rule.Domain}|{rule.Action}|{rule.IncludeSubdomains}|{rule.ApplicationPath}|{rule.Enabled}",
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
    }
}

public static class DomainName
{
    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var candidate = value.Trim();
        if (candidate.Contains("://", StringComparison.Ordinal) ||
            candidate.Contains('/') ||
            candidate.Contains('\\') ||
            candidate.Contains(':') ||
            candidate.Contains('@') ||
            candidate.Contains('?') ||
            candidate.Contains('#') ||
            candidate.Contains('*'))
        {
            return false;
        }

        if (candidate.EndsWith("..", StringComparison.Ordinal))
            return false;
        if (candidate.EndsWith(".", StringComparison.Ordinal))
            candidate = candidate[..^1];

        try
        {
            var idn = new IdnMapping { UseStd3AsciiRules = true };
            var ascii = idn.GetAscii(candidate).ToLowerInvariant();

            if (ascii.Length is 0 or > 253 ||
                IPAddress.TryParse(ascii, out _) ||
                Uri.CheckHostName(ascii) != UriHostNameType.Dns)
            {
                return false;
            }

            var labels = ascii.Split('.');
            if (labels.Any(label =>
                    label.Length is 0 or > 63 ||
                    label[0] == '-' ||
                    label[^1] == '-' ||
                    label.Any(character =>
                        !(character is >= 'a' and <= 'z') &&
                        !(character is >= '0' and <= '9') &&
                        character != '-')))
            {
                return false;
            }

            normalized = ascii;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}

public sealed class DomainPolicyEvaluator
{
    private readonly DomainPolicyRule[] _rules;

    public DomainPolicyEvaluator(IEnumerable<DomainPolicyRule>? rules = null)
    {
        _rules = DomainPolicyRules.Normalize(rules ?? Array.Empty<DomainPolicyRule>());
    }

    public IReadOnlyList<DomainPolicyRule> Rules => _rules;

    public DomainPolicyDecision Evaluate(string? host, string? applicationPath = null)
    {
        if (!DomainName.TryNormalize(host, out var normalizedHost))
        {
            return new DomainPolicyDecision(
                IsBlocked: false,
                NormalizedHost: string.Empty,
                MatchedRule: null,
                Reason: "Invalid host; allowed by fail-open policy.");
        }

        string? normalizedApplicationPath = null;
        if (!string.IsNullOrWhiteSpace(applicationPath) &&
            Path.IsPathFullyQualified(applicationPath))
        {
            try
            {
                normalizedApplicationPath = Path.GetFullPath(applicationPath);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                normalizedApplicationPath = null;
            }
        }

        var matched = _rules
            .Where(rule => rule.Enabled)
            .Where(rule => rule.ApplicationPath is null ||
                           (normalizedApplicationPath is not null &&
                            string.Equals(
                                Path.GetFullPath(rule.ApplicationPath),
                                normalizedApplicationPath,
                                StringComparison.OrdinalIgnoreCase)))
            .Where(rule => MatchesDomain(normalizedHost, rule.Domain, rule.IncludeSubdomains))
            .OrderByDescending(rule => rule.Domain.Length)
            .ThenByDescending(rule => rule.ApplicationPath is not null)
            .ThenByDescending(rule => rule.Action == DomainPolicyAction.Allow)
            .FirstOrDefault();

        if (matched is null)
        {
            return new DomainPolicyDecision(
                IsBlocked: false,
                NormalizedHost: normalizedHost,
                MatchedRule: null,
                Reason: "No matching rule; allowed by default.");
        }

        return new DomainPolicyDecision(
            IsBlocked: matched.Action == DomainPolicyAction.Block,
            NormalizedHost: normalizedHost,
            MatchedRule: matched,
            Reason: matched.Action == DomainPolicyAction.Block
                ? "Blocked by the matching domain policy rule."
                : "Allowed by the matching domain policy exception.");
    }

    private static bool MatchesDomain(string host, string ruleDomain, bool includeSubdomains)
    {
        if (string.Equals(host, ruleDomain, StringComparison.OrdinalIgnoreCase))
            return true;

        return includeSubdomains &&
               host.Length > ruleDomain.Length &&
               host.EndsWith("." + ruleDomain, StringComparison.OrdinalIgnoreCase);
    }
}
