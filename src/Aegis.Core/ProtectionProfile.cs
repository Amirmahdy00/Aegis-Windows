namespace Aegis.Core;

public enum ProtectionScope
{
    Applications,
    Web,
    Both
}

public enum ProtectionIntensity
{
    Light,
    Balanced,
    Strict
}

public enum BrowserProtectionMode
{
    Extension,
    System,
    Both
}

public sealed record ProtectionProfile(
    ProtectionScope Scope,
    ProtectionIntensity Intensity,
    BrowserProtectionMode BrowserMode)
{
    public static ProtectionProfile Default { get; } = new(
        ProtectionScope.Both,
        ProtectionIntensity.Balanced,
        BrowserProtectionMode.System);
}
