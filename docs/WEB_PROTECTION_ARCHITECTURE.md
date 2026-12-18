# Web Protection Architecture (Milestone 10)

## Goal

Protect web browsing across Windows browsers only while the user is actively using a browser. Keep the core policy local-first, avoid continuous high-frequency work, and do not interfere with unrelated applications.

This document records the implementation boundary for the first web-protection milestone. It does not claim that domain blocking is implemented.

## First-release scope

- Cover installed browsers across the Windows user environment, not only applications selected in the application catalog.
- Start with domain-level policy (for example, block a hostname and its subdomains).
- Do not claim full URL path, page-content, or in-page element blocking.
- Keep allow rules for explicitly exempted domains and applications as a later policy layer.
- Keep policy data and decisions local; no cloud dependency is required.

## Active browser definition

A browser is considered actively used when all of the following are true:

1. Its top-level window is the foreground window in the interactive user's session.
2. The foreground window belongs to a recognized browser executable.
3. The interactive session has received user input within a configurable idle window.

The initial idle window should be configurable and conservative (suggested starting value: 60 seconds). If another application becomes foreground, the browser becomes inactive immediately. If the user is idle beyond the threshold, browser protection is suspended until activity resumes.

Do not install a global keyboard hook or record keystrokes. Use foreground-window ownership and the Windows last-input timestamp only; do not collect input content.

## Component boundaries

### User-session activity agent

A lightweight per-user component is responsible for:

- Detecting the foreground window and resolving its owning process.
- Identifying browser executables using the Windows StartMenuInternet registration catalog (HKCU/HKLM, 32-bit/64-bit registry views), a maintained fallback list of common browser process names, and cached ProductName/FileDescription/CompanyName metadata for unregistered portable browsers.
- Checking the last-input idle duration.
- Sending only state transitions (BrowserActive, BrowserInactive) to the Windows service over an authenticated, ACL-restricted IPC channel.
- Sleeping or using a low-frequency check when no browser process is present; avoiding continuous polling when no browser is open.

The agent must run in the interactive user session. The Windows service runs in Session 0 and must not attempt to infer the user's foreground window from its own session.

### Windows service

The service remains responsible for:

- Persisting the local domain policy and application/domain exceptions.
- Validating IPC messages and enforcing authorization.
- Owning the lifecycle of the network enforcement component.
- Enabling enforcement only while at least one interactive session reports an active browser.
- Disabling browser-specific enforcement when all browser sessions are inactive.
- Keeping selected-application monitoring separate from browser activity state.

### Network enforcement

The enforcement layer must identify the originating application and apply domain policy without blocking unrelated non-browser traffic.

Windows Filtering Platform (WFP) is the likely long-term enforcement foundation, but a production-grade implementation must evaluate the required ALE layers, application identity matching, DNS visibility, IPv4/IPv6 behavior, service/driver packaging, signing, rollback, and failure-safe behavior. A kernel callout driver is not a small managed-code feature and must not be represented as implemented by merely adding firewall rules.

No enforcement technology is selected as production-ready by this design note. A prototype must prove that non-browser traffic remains unaffected before it is enabled by default.

## DNS, HTTPS, and DoH limitations

- Domain-level blocking can act on hostname information when it is visible to the chosen enforcement path.
- HTTPS encrypts URL paths and page content; domain blocking does not reveal or block arbitrary page paths.
- DNS-over-HTTPS (DoH), DNS-over-TLS, cached DNS answers, QUIC, VPNs, proxies, and browser-specific secure DNS can bypass or reduce visibility for DNS-only approaches.
- The product must disclose these limitations and must not claim complete web filtering until tested against them.

## Resource policy

- No browser process present: no active browser polling or enforcement work.
- Browser process present but not foreground: low-frequency or event-assisted detection; no browser enforcement.
- Browser foreground and recent user input: enable the policy state.
- Browser loses foreground or the session becomes idle: suspend browser-specific enforcement.
- Use transition-based IPC and avoid sending repeated identical state messages. While a browser is foreground and the user is recently active, check idle state every second; after the idle threshold is exceeded, reduce the check interval to 10 seconds. With no browser foreground, stop the timer entirely.
- Measure idle CPU, working set, wakeups, and transition latency before release.

## Security and reliability requirements

- Do not trust a client-provided executable name alone; resolve and validate process identity on the user-session side and validate the IPC caller on the service side.
- Handle multiple logged-in sessions independently; one user's active browser must not silently activate policy for every user session.
- Fail safely: a crashed activity agent must not leave stale active state indefinitely.
- Provide explicit service/agent status and diagnostic logs without collecting browsing history or page content.
- Keep uninstall and rollback paths available before enabling network enforcement.

## Implementation sequence

1. [x] Add the user-session activity agent and initial browser identity catalog.
2. [x] Add service IPC for browser activity transitions, sender/process validation, and stale-state expiry.
3. [x] Add dependency-free smoke tests for quoted/unquoted registry command parsing, malformed/relative commands, and executable metadata recognition. [ ] Add integration tests for foreground changes, idle timeout, multiple sessions, and agent crash recovery.
4. [ ] Verify runtime IPC behavior on a Windows machine, including multiple sessions and service restarts.
5. [x] Add a local domain-policy evaluation prototype with hostname normalization, subdomain matching, application-scoped rules, explicit allow exceptions, and fail-open handling for invalid host input. This is policy evaluation only; it does not intercept or block network traffic.
6. [ ] Integrate the policy evaluator with a per-browser network enforcement prototype and prove unrelated applications remain unaffected.
7. [ ] Evaluate WFP layers, DNS visibility, IPv4/IPv6 behavior, and packaging/signing requirements before production enforcement.

## Current status

The browser activity agent and its named-pipe service integration are implemented as a prototype. Browser identity uses registered StartMenuInternet entries, common process names, and a 15-minute-cached executable metadata heuristic for unregistered portable apps. Apps with absent or generic version metadata may still be missed, so runtime coverage is not guaranteed. Metadata matching excludes known non-browser helpers such as WebView runtimes and remote-desktop hosts to reduce false positives. Runtime testing is still required. A local domain-policy evaluator and ProgramData persistence foundation are implemented. The service reports the policy as EvaluationOnly and explicitly reports domainEnforcementEnabled=false. No browser-domain enforcement, WFP filter, DNS interception, or URL/content blocking is implemented yet.
