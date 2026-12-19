namespace Aegis.UI;

public static class ApplicationSearch
{
    public static bool Matches(ApplicationEntry application, string? query)
    {
        ArgumentNullException.ThrowIfNull(application);

        if (string.IsNullOrWhiteSpace(query))
            return true;

        var term = query.Trim();
        return application.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
               application.ExecutablePath.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
