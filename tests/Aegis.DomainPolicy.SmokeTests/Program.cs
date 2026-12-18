using Aegis.Core;

var failures = 0;
var tests = new (string Name, Func<bool> Run)[]
{
    ("blocks exact hostname", () =>
        new DomainPolicyEvaluator([new("bad.example", DomainPolicyAction.Block)])
            .Evaluate("bad.example").IsBlocked),

    ("blocks subdomains at a DNS label boundary", () =>
        new DomainPolicyEvaluator([new("example.com", DomainPolicyAction.Block)])
            .Evaluate("ads.example.com").IsBlocked),

    ("does not block a lookalike suffix", () =>
        !new DomainPolicyEvaluator([new("example.com", DomainPolicyAction.Block)])
            .Evaluate("notexample.com").IsBlocked),

    ("normalizes case and one trailing DNS dot", () =>
        new DomainPolicyEvaluator([new("Example.COM", DomainPolicyAction.Block)])
            .Evaluate("ADS.Example.Com.").IsBlocked),

    ("normalizes internationalized domain names", () =>
        new DomainPolicyEvaluator([new("bücher.example", DomainPolicyAction.Block)])
            .Evaluate("shop.xn--bcher-kva.example").IsBlocked),

    ("fails open for an IP address", () =>
        !new DomainPolicyEvaluator([new("example.com", DomainPolicyAction.Block)])
            .Evaluate("192.0.2.1").IsBlocked),

    ("fails open for a URL instead of a hostname", () =>
        !new DomainPolicyEvaluator([new("example.com", DomainPolicyAction.Block)])
            .Evaluate("https://example.com/path").IsBlocked),

    ("explicit allow rule wins a same-domain tie", () =>
        !new DomainPolicyEvaluator([
            new("example.com", DomainPolicyAction.Block),
            new("example.com", DomainPolicyAction.Allow)
        ]).Evaluate("example.com").IsBlocked),

    ("more-specific child block wins over broader parent allow", () =>
        new DomainPolicyEvaluator([
            new("example.com", DomainPolicyAction.Allow),
            new("ads.example.com", DomainPolicyAction.Block)
        ]).Evaluate("tracker.ads.example.com").IsBlocked),

    ("application-specific allow overrides a global block", () =>
        !new DomainPolicyEvaluator([
            new("example.com", DomainPolicyAction.Block),
            new("example.com", DomainPolicyAction.Allow, ApplicationPath: @"C:\Browser\chrome.exe")
        ]).Evaluate("example.com", @"c:\browser\CHROME.exe").IsBlocked),

    ("application-specific rule does not affect another application", () =>
        new DomainPolicyEvaluator([
            new("example.com", DomainPolicyAction.Allow, ApplicationPath: @"C:\Browser\chrome.exe")
        ]).Evaluate("example.com", @"C:\Browser\firefox.exe").MatchedRule is null),

    ("exact-host rule does not include subdomains", () =>
        !new DomainPolicyEvaluator([
            new("example.com", DomainPolicyAction.Block, IncludeSubdomains: false)
        ]).Evaluate("sub.example.com").IsBlocked),

    ("disabled rules are ignored", () =>
        !new DomainPolicyEvaluator([
            new("example.com", DomainPolicyAction.Block, Enabled: false)
        ]).Evaluate("example.com").IsBlocked),

    ("rejects wildcard input in normalized rules", () =>
        Throws<ArgumentException>(() =>
            DomainPolicyRules.Normalize([new("*.example.com", DomainPolicyAction.Block)]))),

    ("rejects relative application-scoped rules", () =>
        Throws<ArgumentException>(() =>
            DomainPolicyRules.Normalize([new("example.com", DomainPolicyAction.Allow, ApplicationPath: "chrome.exe")]))),

    ("rejects IP addresses as domain rules", () =>
        Throws<ArgumentException>(() =>
            DomainPolicyRules.Normalize([new("203.0.113.8", DomainPolicyAction.Block)]))),

    ("allows unknown domains by default", () =>
        !new DomainPolicyEvaluator([new("example.com", DomainPolicyAction.Block)])
            .Evaluate("safe.test").IsBlocked)
};

foreach (var test in tests)
{
    bool passed;
    try
    {
        passed = test.Run();
    }
    catch (Exception ex)
    {
        Console.WriteLine($"FAIL: {test.Name} ({ex.GetType().Name}: {ex.Message})");
        failures++;
        continue;
    }

    Console.WriteLine($"{(passed ? "PASS" : "FAIL")}: {test.Name}");
    if (!passed) failures++;
}

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} domain policy test(s) failed.");
    return 1;
}

Console.WriteLine($"All {tests.Length} domain policy tests passed.");
return 0;

static bool Throws<TException>(Action action) where TException : Exception
{
    try
    {
        action();
        return false;
    }
    catch (TException)
    {
        return true;
    }
}
