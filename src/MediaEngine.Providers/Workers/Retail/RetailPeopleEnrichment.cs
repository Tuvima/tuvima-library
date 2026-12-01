using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// Queues the people of a file that found no media match through the durable operation list.
/// </summary>
public sealed class RetailPeopleEnrichment
{
    private readonly IMediaOperationRepository _operations;

    public RetailPeopleEnrichment(
        IMediaOperationRepository operations)
    {
        _operations = operations;
    }

    internal async Task EnrichPeopleWithoutMediaMatchAsync(Guid entityId, CancellationToken ct)
    {
        // People enrichment always goes through the durable operation list; the in-line path that ran when the list was missing
        // is gone now that the list is a required helper (health pass WP5).
        await _operations.EnsureAsync(new MediaOperation
        {
            OperationType = "enrichment.people",
            OperationKind = "enrichment",
            EntityId = entityId,
            EntityKind = "media_asset",
            QueueName = "people",
            Status = MediaOperationStatus.Queued,
            IdempotencyKey = $"people:retail:{entityId}:v1",
        }, ct).ConfigureAwait(false);
    }
}
