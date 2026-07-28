using System.Text.RegularExpressions;

namespace CodexUsageCenter.Domain;

public static partial class ModelNameNormalizer
{
    private static readonly string[] KnownPrefixes =
    [
        "openai/",
        "openai:",
        "models/"
    ];

    public static string Normalize(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return "unknown";
        }

        var normalized = model.Trim().ToLowerInvariant();
        foreach (var prefix in KnownPrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.Ordinal))
            {
                normalized = normalized[prefix.Length..];
                break;
            }
        }

        var deploymentSeparator = normalized.IndexOf('@');
        if (deploymentSeparator >= 0)
        {
            normalized = normalized[..deploymentSeparator];
        }

        normalized = WhitespaceRegex().Replace(normalized, "-");
        normalized = DateSuffixRegex().Replace(normalized, string.Empty);
        return string.IsNullOrWhiteSpace(normalized) ? "unknown" : normalized;
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"-(?:\d{4}-\d{2}-\d{2}|\d{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex DateSuffixRegex();
}
