using System.Text.Json;

namespace CodexUsageCenter.Infrastructure.Pricing;

internal sealed class JsonPriceBookStore
{
    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public JsonPriceBookStore(string? path = null)
    {
        Path = System.IO.Path.GetFullPath(path ?? GetDefaultPath());
    }

    public string Path { get; }

    public bool Exists => File.Exists(Path);

    public async ValueTask<IReadOnlyList<PriceRow>> LoadAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(Path))
        {
            return [];
        }

        try
        {
            await using FileStream stream = new(
                Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);
            PriceBookDocument? document =
                await JsonSerializer.DeserializeAsync<PriceBookDocument>(
                        stream,
                        SerializerOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
            return document?.Prices ?? [];
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The model price book at '{Path}' is not valid JSON.",
                exception);
        }
    }

    public async ValueTask SaveAsync(
        IReadOnlyCollection<PriceRow> prices,
        CancellationToken cancellationToken)
    {
        string? directory = System.IO.Path.GetDirectoryName(Path);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException("The price-book path has no parent directory.");
        }

        Directory.CreateDirectory(directory);
        string temporaryPath = System.IO.Path.Combine(
            directory,
            $"{System.IO.Path.GetFileName(Path)}.{Guid.NewGuid():N}.tmp");

        try
        {
            PriceBookDocument document = new(2, prices.OrderBy(
                    static price => price.Model,
                    StringComparer.OrdinalIgnoreCase)
                .ToArray());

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
                        document,
                        SerializerOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, Path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static string GetDefaultPath()
    {
        string localAppData =
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return System.IO.Path.Combine(
            localAppData,
            "CodexUsageCenter",
            "model-prices.json");
    }

    internal sealed record PriceRow(
        string Model,
        decimal InputUsdPerMillion,
        decimal CachedInputUsdPerMillion,
        decimal CacheWriteUsdPerMillion,
        decimal OutputUsdPerMillion,
        DateTimeOffset UpdatedAt,
        bool IsEditableExample,
        string? Source = null,
        string? SourceModelId = null);

    private sealed record PriceBookDocument(int SchemaVersion, IReadOnlyList<PriceRow> Prices);
}
