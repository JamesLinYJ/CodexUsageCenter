using CodexUsageCenter.Domain;
using CodexUsageCenter.Infrastructure.Settings;

namespace CodexUsageCenter.Tests;

public sealed class JsonSettingsServiceTests
{
    [Fact]
    public async Task LoadWithoutFile_ReturnsUsdAutoSystemDefaults()
    {
        using var directory = new TestDirectory();
        using var service = new JsonSettingsService(directory.File("settings.json"));

        AppSettings settings = await service.LoadAsync();

        Assert.Equal("USD", settings.DisplayCurrency);
        Assert.Equal(ExchangeRateMode.Auto, settings.ExchangeRateMode);
        Assert.Equal(1m, settings.ManualUsdRate);
        Assert.Equal(AppThemeMode.System, settings.ThemeMode);
        Assert.Equal(0.42d, settings.GlassOpacity);
        Assert.True(settings.AutoSync);
        Assert.True(Path.IsPathFullyQualified(settings.CodexDataPath));
        Assert.Null(service.LastLoadWarning);
    }

    [Fact]
    public async Task SaveAndReload_RoundTripsManualCurrencySettings()
    {
        using var directory = new TestDirectory();
        string settingsPath = directory.File("settings.json");
        var expected = new AppSettings(
            directory.File("codex-data"),
            " cny ",
            ExchangeRateMode.Manual,
            7.25m,
            AppThemeMode.Dark,
            0.42d,
            AutoSync: false);

        using (var writer = new JsonSettingsService(settingsPath))
        {
            await writer.SaveAsync(expected);
        }

        using var reader = new JsonSettingsService(settingsPath);
        AppSettings actual = await reader.LoadAsync();

        Assert.Equal(Path.GetFullPath(expected.CodexDataPath), actual.CodexDataPath);
        Assert.Equal("CNY", actual.DisplayCurrency);
        Assert.Equal(ExchangeRateMode.Manual, actual.ExchangeRateMode);
        Assert.Equal(7.25m, actual.ManualUsdRate);
        Assert.Equal(AppThemeMode.Dark, actual.ThemeMode);
        Assert.Equal(0.42d, actual.GlassOpacity);
        Assert.False(actual.AutoSync);
    }

    [Fact]
    public async Task Save_AlwaysNormalizesUsdManualRateToOne()
    {
        using var directory = new TestDirectory();
        using var service = new JsonSettingsService(directory.File("settings.json"));
        var settings = AppSettings.CreateDefault(directory.File("codex")) with
        {
            DisplayCurrency = "usd",
            ExchangeRateMode = ExchangeRateMode.Manual,
            ManualUsdRate = 9.99m,
        };

        await service.SaveAsync(settings);

        Assert.Equal(1m, (await service.LoadAsync()).ManualUsdRate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Save_RejectsNonPositiveManualRate(double invalidRate)
    {
        using var directory = new TestDirectory();
        using var service = new JsonSettingsService(directory.File("settings.json"));
        AppSettings settings = AppSettings.CreateDefault(directory.File("codex")) with
        {
            DisplayCurrency = "CNY",
            ManualUsdRate = (decimal)invalidRate,
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => service.SaveAsync(settings));
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public async Task Save_RejectsOpacityOutsideUnitInterval(double opacity)
    {
        using var directory = new TestDirectory();
        using var service = new JsonSettingsService(directory.File("settings.json"));
        AppSettings settings = AppSettings.CreateDefault(directory.File("codex")) with
        {
            GlassOpacity = opacity,
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => service.SaveAsync(settings));
    }

    [Fact]
    public async Task LoadMalformedJson_FallsBackToDefaultsWithWarning()
    {
        using var directory = new TestDirectory();
        string path = directory.File("settings.json");
        await File.WriteAllTextAsync(path, "{ not json");
        using var service = new JsonSettingsService(path);

        AppSettings settings = await service.LoadAsync();

        Assert.Equal("USD", settings.DisplayCurrency);
        Assert.NotNull(service.LastLoadWarning);
    }
}
