namespace Aegis.Core;

public static class ServiceProtocol
{
    public const string PipeName = "Aegis.Control";
    public const string StatusCommand = "STATUS";
    public const string SetApplicationsCommand = "SET_APPS";
    public const string BrowserActivityCommand = "BROWSER_STATE";
    public const string GetDomainPolicyCommand = "GET_DOMAIN_POLICY";
    public const string SetDomainPolicyCommand = "SET_DOMAIN_POLICY";
    public const string EvaluateDomainCommand = "EVALUATE_DOMAIN";
    public const int MaximumApplications = 256;
    public const int MaximumMessageLength = 64 * 1024;
}

public sealed record BrowserActivityMessage(
    bool Active,
    int BrowserProcessId,
    string? BrowserPath);

public sealed record DomainPolicyEvaluationRequest(
    string Host,
    string? ApplicationPath = null);
