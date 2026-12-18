namespace Aegis.Core;

public static class ServiceProtocol
{
    public const string PipeName = "Aegis.Control";
    public const string StatusCommand = "STATUS";
    public const string SetApplicationsCommand = "SET_APPS";
    public const string BrowserActivityCommand = "BROWSER_STATE";
    public const int MaximumApplications = 256;
    public const int MaximumMessageLength = 64 * 1024;
}

public sealed record BrowserActivityMessage(
    bool Active,
    int BrowserProcessId,
    string? BrowserPath);
