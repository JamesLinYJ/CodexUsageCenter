namespace CodexUsageCenter.Infrastructure.Settings;

internal static class CurrencyCode
{
    public static string Normalize(string currency)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        string normalized = currency.Trim().ToUpperInvariant();
        if (normalized.Length != 3 ||
            normalized.Any(static character => character is < 'A' or > 'Z'))
        {
            throw new ArgumentException(
                "Currency codes must contain exactly three ASCII letters.",
                nameof(currency));
        }

        return normalized;
    }
}
