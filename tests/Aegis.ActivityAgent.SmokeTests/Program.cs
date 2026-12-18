using Aegis.ActivityAgent;

var cases = new (string Name, string Command, string? Expected)[]
{
    (
        "quoted executable path with spaces",
        "\"C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe\" --single-argument \"%1\"",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
    ),
    (
        "unquoted executable path with spaces",
        @"C:\Program Files\Mozilla Firefox\firefox.exe -osint -url ""%1""",
        @"C:\Program Files\Mozilla Firefox\firefox.exe"
    ),
    (
        "malformed quoted command",
        "\"C:\\Browser\\browser.exe --profile default",
        null
    ),
    (
        "command without executable",
        "browser --profile default",
        null
    ),
    (
        "relative executable path",
        "\"browser.exe\" --profile default",
        null
    )
};

var failures = 0;
foreach (var testCase in cases)
{
    var actual = BrowserCatalog.ExtractExecutablePath(testCase.Command);
    var passed = string.Equals(actual, testCase.Expected, StringComparison.OrdinalIgnoreCase);
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")}: {testCase.Name}");
    if (!passed)
    {
        Console.WriteLine($"  Expected: {testCase.Expected ?? "<null>"}");
        Console.WriteLine($"  Actual:   {actual ?? "<null>"}");
        failures++;
    }
}

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} browser catalog smoke test(s) failed.");
    return 1;
}

Console.WriteLine($"All {cases.Length} browser catalog smoke tests passed.");
return 0;
