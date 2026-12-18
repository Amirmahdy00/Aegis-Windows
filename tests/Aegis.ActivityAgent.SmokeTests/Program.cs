using Aegis.ActivityAgent;
using Aegis.UI;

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

var searchEntry = new ApplicationEntry(
    "Google Chrome",
    @"C:\Program Files\Google\Chrome\Application\chrome.exe");
var searchCases = new (string Name, string Query, bool Expected)[]
{
    ("search by display name", "chrome", true),
    ("search by executable path", "Google\\Chrome", true),
    ("search is case-insensitive", "GOOGLE CHROME", true),
    ("search with no query shows all apps", "", true),
    ("unmatched search hides app", "firefox", false)
};
foreach (var testCase in searchCases)
{
    var actual = ApplicationSearch.Matches(searchEntry, testCase.Query);
    var passed = actual == testCase.Expected;
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")}: {testCase.Name}");
    if (!passed)
    {
        Console.WriteLine($"  Expected: {testCase.Expected}");
        Console.WriteLine($"  Actual:   {actual}");
        failures++;
    }
}

var discoveredApplications = ApplicationCatalog.Discover();
var programRoots = new[]
{
    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
}.Where(path => !string.IsNullOrWhiteSpace(path));
var installedChromePaths = programRoots
    .Select(root => Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe"))
    .Where(File.Exists)
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();

if (installedChromePaths.Length == 0)
{
    Console.WriteLine("SKIP: Google Chrome is not installed in a standard location on this runner.");
}
else
{
    foreach (var chromePath in installedChromePaths)
    {
        var found = discoveredApplications.Any(application =>
            string.Equals(application.ExecutablePath, Path.GetFullPath(chromePath), StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"{(found ? "PASS" : "FAIL")}: discover installed Google Chrome");
        if (!found)
        {
            Console.WriteLine($"  Missing: {chromePath}");
            failures++;
        }
    }
}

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

Console.WriteLine($"All {commandCases.Length + metadataCases.Length + searchCases.Length} browser identity and application search smoke tests passed.");
return 0;
