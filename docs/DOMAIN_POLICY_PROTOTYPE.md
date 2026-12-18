# Domain Policy Prototype

## Scope

This milestone adds local domain-policy data and deterministic policy evaluation. It does **not** intercept DNS, inspect browser traffic, install firewall rules, or block network connections.

## Rule model

A rule contains:
- A hostname, not a full URL, IP address, wildcard, or URL path.
- An action: `Block` or `Allow`.
- Whether subdomains are included (enabled by default).
- An optional absolute executable path to scope the rule to one application.
- An enabled/disabled flag.

Hostnames are normalized to lower-case ASCII using IDN rules. A single terminal DNS dot is accepted and removed. Invalid host input is handled fail-open by the evaluator.

## Matching precedence

1. Only enabled rules whose application scope matches are considered.
2. A more-specific hostname rule wins over a broader parent-domain rule.
3. At equal hostname specificity, an application-scoped rule wins over a global rule.
4. If equally specific rules still tie, an explicit `Allow` wins over `Block`.
5. If no rule matches, the result is allowed.

Subdomain matching checks DNS label boundaries, so `notexample.com` does not match a rule for `example.com`.

## Persistence

The Windows service stores normalized rules in:

`%ProgramData%\Aegis\Service\domain-policy.json`

The store is local, size-bounded, written via a temporary file, and limited to 1,000 rules. The service loads the policy at startup and reports its rule count and `EvaluationOnly` state through its status response. Authenticated UI-only IPC commands now support reading rules, replacing the local rule set, and evaluating a hostname against the active in-memory policy.

## Verification

The dependency-free `Aegis.DomainPolicy.SmokeTests` project covers exact and subdomain matches, lookalike domains, IDN normalization, invalid host fail-open behavior, allow exceptions, application-specific scope, exact-host rules, disabled rules, and invalid policy input. The Windows runtime test invokes the installed UI executable to save a temporary test policy, evaluate both block and allow cases through the service, and read the saved rules back.

## Not yet implemented

- A UI to add, edit, import, and remove domain rules.
- A secure IPC command to update policy at runtime.
- Browser-to-hostname observation and hostname-to-connection attribution.
- Network enforcement, including a WFP prototype.
- Validation that unrelated non-browser applications remain unaffected.
- Tests for DNS caching, DoH, DoT, QUIC, VPNs, proxies, IPv4/IPv6, and multiple interactive sessions.

The service explicitly reports `domainEnforcementEnabled=false`. Do not describe this milestone as active domain blocking.
