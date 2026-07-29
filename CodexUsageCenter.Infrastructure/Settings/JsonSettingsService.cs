using System.Text.Json;
using System.Text.Json.Serialization;
using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Infrastructure.Settings;

/// <summary>
/// Persists settings as a small, human-readable JSON document. Writes are serialized
/// and committed through a same-directory temporary file so an interrupted write does
/// not replace the last known-good settings file.
/// </summary>
public sealed class JsonSettingsService : ISettingsService, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppSettings? _cachedSettings;
    private bool _disposed;

    public JsonSettingsService(string? settingsPath = null)
    {
        SettingsPath = Path.GetFullPath(settingsPath ?? GetDefaultSettingsPath());
    }

    public event EventHandler<AppSettings>? SettingsChanged;

    public string SettingsPath { get; }

    public string? LastLoadWarning { get; private set; }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(_disposed, this);

        AppSettings normalized = Normalize(settings);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SaveCoreAsync(normalized, cancellationToken).ConfigureAwait(false);
            _cachedSettings = normalized;
            LastLoadWarning = null;
        }
        finally
        {
            _gate.Release();
        }

        SettingsChanged?.Invoke(this, normalized);
    }

    public async Task<AppSettings> UpdateAsync(
        Func<AppSettings, AppSettings> update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ObjectDisposedException.ThrowIf(_disposed, this);

        AppSettings updated;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AppSettings current = await LoadCoreAsync(cancellationToken).ConfigureAwait(false);
            updated = Normalize(
                update(current) ??
                throw new InvalidOperationException("The settings update returned null."));

            await SaveCoreAsync(updated, cancellationToken).ConfigureAwait(false);
            _cachedSettings = updated;
            LastLoadWarning = null;
        }
        finally
        {
            _gate.Release();
        }

        SettingsChanged?.Invoke(this, updated);
        return updated;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _gate.Dispose();
        _disposed = true;
    }

    private async ValueTask<AppSettings> LoadCoreAsync(CancellationToken cancellationToken)
    {
        if (_cachedSettings is not null)
        {
            return _cachedSettings;
        }

        if (!File.Exists(SettingsPath))
        {
            _cachedSettings = CreateDefault();
            LastLoadWarning = null;
            return _cachedSettings;
        }

        try
        {
            await using FileStream stream = new(
                SettingsPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);

            AppSettings? deserialized =
                await JsonSerializer.DeserializeAsync<AppSettings>(
                        stream,
                        SerializerOptions,
                        cancellationToken)
                    .ConfigureAwait(false);

            _cachedSettings = Normalize(
                deserialized ??
                throw new JsonException("The settings document was empty."));
            LastLoadWarning = null;
            return _cachedSettings;
        }
        catch (Exception exception) when (
            exception is JsonException or IOException or UnauthorizedAccessException or
            ArgumentException)
        {
            _cachedSettings = CreateDefault();
            LastLoadWarning =
                $"Could not load settings from '{SettingsPath}'. Defaults are active. {exception.Message}";
            return _cachedSettings;
        }
    }

    private async ValueTask SaveCoreAsync(
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(SettingsPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException("The settings path has no parent directory.");
        }

        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(
            directory,
            $"{Path.GetFileName(SettingsPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (FileStream stream = new(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 4096,
                             useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                        stream,
                        settings,
                        SerializerOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, SettingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string GetDefaultSettingsPath()
    {
        string localAppData =
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "CodexUsageCenter", "settings.json");
    }

    private static AppSettings CreateDefault()
    {
        string profile =
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new AppSettings(
            Path.Combine(profile, ".codex"),
            "USD",
            ExchangeRateMode.Auto,
            1m,
            AppThemeMode.System,
            0.42d,
            true,
            LiquidGlassPreferences.Default);
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        string codexDataPath = string.IsNullOrWhiteSpace(settings.CodexDataPath)
            ? CreateDefault().CodexDataPath
            : Path.GetFullPath(
                Environment.ExpandEnvironmentVariables(settings.CodexDataPath.Trim()));
        string displayCurrency = CurrencyCode.Normalize(settings.DisplayCurrency);

        if (settings.ManualUsdRate <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(settings.ManualUsdRate),
                settings.ManualUsdRate,
                "The manual USD conversion rate must be greater than zero.");
        }

        if (!double.IsFinite(settings.GlassOpacity) ||
            settings.GlassOpacity is < 0d or > 1d)
        {
            throw new ArgumentOutOfRangeException(
                nameof(settings.GlassOpacity),
                settings.GlassOpacity,
                "Glass opacity must be between zero and one.");
        }

        LiquidGlassPreferences liquidGlass =
            settings.GetEffectiveLiquidGlass();
        LiquidGlassQualityMode quality =
            Enum.IsDefined(liquidGlass.Quality)
                ? liquidGlass.Quality
                : LiquidGlassQualityMode.Auto;

        return settings with
        {
            CodexDataPath = codexDataPath,
            DisplayCurrency = displayCurrency,
            ManualUsdRate = displayCurrency == "USD" ? 1m : settings.ManualUsdRate,
            LiquidGlass = liquidGlass with
            {
                Quality = quality,
                MaximumFrameRate = Math.Clamp(
                    liquidGlass.MaximumFrameRate,
                    15,
                    120),
            },
        };
    }
}
