using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Reading;

namespace MediaEngine.Api.Services.Reading;

/// <summary>
/// Reads the title, author and Series of a title from the catalogue for the reader's top line (PDF and comic reader spec section 4).
/// Presentation only: nothing here is used to decide access.
/// </summary>
public sealed class ReaderTitleService(IDatabaseConnection database) : IReaderTitleService
{
    public Task<ReaderTitle> GetAsync(Guid assetId, bool isComic, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        var rows = ReaderTitleReadRepository.QueryTopLineFacts(connection, assetId, ct);

        string? Pick(string key) => rows.FirstOrDefault(r => r.Key == key && !string.IsNullOrWhiteSpace(r.Value)).Value?.Trim();

        var title = Pick(MetadataFieldConstants.Title);
        string? subtitle;
        if (isComic)
        {
            var series = Pick(MetadataFieldConstants.Series);
            var position = Pick(MetadataFieldConstants.SeriesPosition);
            subtitle = series is null ? Pick(MetadataFieldConstants.Author) : position is null ? series : $"{series} #{position}";
        }
        else
        {
            subtitle = Pick(MetadataFieldConstants.Author);
        }

        return Task.FromResult(new ReaderTitle(title, subtitle, isComic ? Pick(MetadataFieldConstants.Series) : null));
    }
}
