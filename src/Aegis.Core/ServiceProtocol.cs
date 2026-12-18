namespace Aegis.Core;

public static class ServiceProtocol
{
    public const string PipeName = "Aegis.Control";
    public const string StatusCommand = "STATUS";
    public const string SetApplicationsCommand = "SET_APPS";
    public const int MaximumApplications = 256;
    public const int MaximumMessageLength = 64 * 1024;
}
