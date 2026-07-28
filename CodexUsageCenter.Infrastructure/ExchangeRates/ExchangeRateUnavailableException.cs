namespace CodexUsageCenter.Infrastructure.ExchangeRates;

public sealed class ExchangeRateUnavailableException : Exception
{
    public ExchangeRateUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
