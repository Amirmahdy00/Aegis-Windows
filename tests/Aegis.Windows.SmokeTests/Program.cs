using Aegis.Core;
using Aegis.UI;

var failures = 0;
var selectedPaths = new[]
{
    @"C:\Program Files\Example App\example.exe",
    @"C:\Users\Test\AppData\Local\Browser\browser.exe"
};

var selectionCases = new (string Name, string? Path, bool Expected)[]
{
    ("matches an exact selected executable", @"C:\Program Files\Example App\example.exe", true),
    ("matches selected executable case-insensitively", @"c:\program files\EXAMPLE APP\EXAMPLE.EXE", true),
    ("matches a selected browser path", @"C:\Users\Test\AppData\Local\Browser\browser.exe", true),
    ("does not match another executable", @"C:\Program Files\Other App\other.exe", false),
    ("does not match the same filename in another folder", @"C:\Temp\example.exe", false),
    ("rejects a relative executable path", "example.exe", false),
    ("rejects an empty path", "", false),
    ("rejects a null path", null, false)
};

foreach (var test in selectionCases)
{
    var actual = SelectedApplicationMatcher.IsSelected(test.Path, selectedPaths);
    Report(test.Name, actual == test.Expected, $"Expected {test.Expected}, received {actual}.");
}

var searchEntry = new ApplicationEntry(
    "Google Chrome",
    @"C:\Program Files\Google\Chrome\Application\chrome.exe");
var searchCases = new (string Name, string Query, bool Expected)[]
{
    ("searches by application name", "chrome", true),
    ("searches by executable path", "Google\\Chrome", true),
    ("search is case-insensitive", "GOOGLE CHROME", true),
    ("empty search displays all applications", "", true),
    ("unmatched search hides the application", "firefox", false)
};

foreach (var test in searchCases)
{
    var actual = ApplicationSearch.Matches(searchEntry, test.Query);
    Report(test.Name, actual == test.Expected, $"Expected {test.Expected}, received {actual}.");
}

var normalized = AegisSettingsStore.Normalize(new AegisSettings(
[
    @"C:\Program Files\Example App\example.exe",
    @"c:\PROGRAM FILES\EXAMPLE APP\EXAMPLE.EXE"
]));
Report("normalizes and deduplicates selected executable paths",
    normalized.ProtectedApplicationPaths.Length == 1);

Report("rejects relative selected executable paths",
    Throws<ArgumentException>(() =>
        AegisSettingsStore.Normalize(new AegisSettings(["example.exe"]))));

Report("rejects non-executable selections",
    Throws<ArgumentException>(() =>
        AegisSettingsStore.Normalize(new AegisSettings([@"C:\Apps\readme.txt"]))));

Report("rejects invalid protection intensity",
    Throws<ArgumentException>(() =>
        AegisSettingsStore.Normalize(new AegisSettings([], (ProtectionIntensity)999))));

if (failures > 0)
{
    Console.Error.WriteLine($"{failures} selected-application test(s) failed.");
    return 1;
}

Console.WriteLine("All selected-application and search smoke tests passed.");
return 0;

void Report(string name, bool passed, string? details = null)
{
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")}: {name}");
    if (!passed)
    {
        if (!string.IsNullOrWhiteSpace(details))
            Console.WriteLine($"  {details}");
        failures++;
    }
}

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
