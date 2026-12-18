using Aegis.ActivityAgent;

var commandCases = new (string Name, string Command, string? Expected)[]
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

var metadataCases = new (string Name, string? Product, string? Description, string? Company, bool Expected)[]
{
    ("portable Chromium browser metadata", "Ungoogled Chromium", "Chromium", "The Chromium Authors", true),
    ("Firefox product metadata", "Firefox", "Firefox", "Mozilla", true),
    ("Microsoft Edge product metadata", "Microsoft Edge", "Microsoft Edge", "Microsoft Corporation", true),
    ("ordinary desktop application", "Visual Studio Code", "Code", "Microsoft Corporation", false),
    ("non-browser app containing ChromeCast", "ChromeCast Companion", "Media Controller", "Example Vendor", false),
    ("Chrome Remote Desktop host", "Chrome Remote Desktop", "Remote Desktop Host", "Google LLC", false),
    ("Microsoft Edge WebView runtime", "Microsoft Edge WebView2", "WebView2 Runtime", "Microsoft Corporation", false),
    ("Zen Browser", "Zen Browser", "Zen Browser", "Zen Browser Ltd.", true),
    ("generic browser helper application", "Browser Companion", "Browser Integration Service", "Example Vendor", false)
};

var failures = 0;
foreach (var testCase in commandCases)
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

foreach (var testCase in metadataCases)
{
    var actual = BrowserCatalog.LooksLikeBrowserMetadata(
        testCase.Product,
        testCase.Description,
        testCase.Company);
    var passed = actual == testCase.Expected;
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")}: {testCase.Name}");
    if (!passed)
    {
        Console.WriteLine($"  Expected: {testCase.Expected}");
        Console.WriteLine($"  Actual:   {actual}");
        failures++;
    }
}

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} browser identity smoke test(s) failed.");
    return 1;
}

Console.WriteLine($"All {commandCases.Length + metadataCases.Length} browser identity smoke tests passed.");
return 0;
