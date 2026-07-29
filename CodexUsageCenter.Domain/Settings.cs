// +-------------------------------------------------------------------------
//
//   CodexUsageCenter - 应用设置与液体玻璃偏好契约
//
//   文件:       CodexUsageCenter.Domain/Settings.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT 10.0.29634.0 x64；.NET SDK 10.0.202；MSBuild 18.3.3.18118；Visual Studio Build Tools 18.5.0；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：定义跨层持久化设置契约；领域层只保存平台无关偏好，由 UI 映射到 WinUI 组件类型。

namespace CodexUsageCenter.Domain;

public enum ExchangeRateMode
{
    Auto,
    Manual
}

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public enum LiquidGlassQualityMode
{
    Auto = 0,
    High = 1,
    EnergySaver = 2
}

public sealed record LiquidGlassPreferences(
    LiquidGlassQualityMode Quality = LiquidGlassQualityMode.Auto,
    int MaximumFrameRate = 60)
{
    public static LiquidGlassPreferences Default { get; } =
        new(LiquidGlassQualityMode.Auto, 60);
}

public sealed record AppSettings(
    string CodexDataPath,
    string DisplayCurrency,
    ExchangeRateMode ExchangeRateMode,
    decimal ManualUsdRate,
    AppThemeMode ThemeMode,
    double GlassOpacity,
    bool AutoSync,
    LiquidGlassPreferences? LiquidGlass = null)
{
    public LiquidGlassPreferences GetEffectiveLiquidGlass() =>
        LiquidGlass ?? LiquidGlassPreferences.Default;

    public static AppSettings CreateDefault(string codexDataPath) =>
        new(
            codexDataPath,
            "USD",
            ExchangeRateMode.Auto,
            1m,
            AppThemeMode.System,
            0.42d,
            true,
            LiquidGlassPreferences.Default);
}

public sealed record ExchangeRateSnapshot(
    IReadOnlyDictionary<string, decimal> RatesFromEur,
    DateTimeOffset PublishedAt,
    DateTimeOffset FetchedAt,
    bool IsStale,
    string? Warning)
{
    public static ExchangeRateSnapshot NotRequired { get; } =
        new(
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
            {
                ["EUR"] = 1m,
                ["USD"] = 1m
            },
            DateTimeOffset.MinValue,
            DateTimeOffset.MinValue,
            false,
            null);

    public static ExchangeRateSnapshot Empty { get; } =
        new(
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
            {
                ["EUR"] = 1m
            },
            DateTimeOffset.MinValue,
            DateTimeOffset.MinValue,
            true,
            "No exchange-rate data has been loaded.");

    public bool TryGetUsdToCurrencyRate(
        string currencyCode,
        out decimal usdToCurrencyRate)
    {
        usdToCurrencyRate = 0m;

        if (string.Equals(currencyCode, "USD", StringComparison.OrdinalIgnoreCase))
        {
            usdToCurrencyRate = 1m;
            return true;
        }

        if (!RatesFromEur.TryGetValue("USD", out var usdPerEur) ||
            usdPerEur <= 0m)
        {
            return false;
        }

        if (!RatesFromEur.TryGetValue(currencyCode, out var currencyPerEur) ||
            currencyPerEur <= 0m)
        {
            return false;
        }

        usdToCurrencyRate = checked(currencyPerEur / usdPerEur);
        return true;
    }
}
