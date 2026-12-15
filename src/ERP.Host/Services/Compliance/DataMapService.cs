using System.Text.Json.Nodes;
using ERP.Compliance;
using ERP.Host.Data;
using ERP.SchemaRegistry;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The host data map service (TDS v3.0 section 10.1, milestone M18):
/// walks the active core schemas registered in the M15 schema registry
/// and collects the x-erplight.personal-data entries with the
/// ERP.Compliance builder. The map is generated, never persisted; the
/// compliance pack export (part 4) embeds it on demand.
/// </summary>
public class DataMapService : IDataMapService
{
    private readonly SchemaRegistryDbContext _registry;
    private readonly ILogger<DataMapService> _logger;

    public DataMapService(SchemaRegistryDbContext registry, ILogger<DataMapService> logger)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<DataMapDocument> GenerateAsync(Guid? tenantId = null, CancellationToken cancellationToken = default)
    {
        var cores = await _registry.Registry
            .Where(entry => entry.Layer == SchemaLayer.Core && entry.Status == SchemaEntryStatus.Active)
            .OrderBy(entry => entry.Module)
            .ThenBy(entry => entry.Entity)
            .ThenByDescending(entry => entry.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        // The registry keeps one active core version per (module, entity);
        // the dedupe keeps the newest when a governance slip lets two
        // through, the same defensive posture the composition takes.
        var entries = new List<PersonalDataEntry>();
        string? previous = null;
        foreach (var row in cores)
        {
            var key = row.Module + "/" + row.Entity;
            if (string.Equals(key, previous, StringComparison.Ordinal))
            {
                continue;
            }

            previous = key;
            entries.AddRange(PersonalDataMapBuilder.Build(row.Module, row.Entity, ParseSchema(row)));
        }

        _logger.LogInformation(
            "Data map: generated {EntryCount} personal-data entries from {SchemaCount} active core schema(s)",
            entries.Count, cores.Count);
        return new DataMapDocument(tenantId, DateTimeOffset.UtcNow, entries);
    }

    private static JsonObject ParseSchema(SchemaRegistryEntry entry)
    {
        if (JsonNode.Parse(entry.SchemaJson) is not JsonObject schema)
        {
            throw new InvalidOperationException(
                "Schema '" + entry.Module + "." + entry.Entity + "' " + entry.Layer
                + " version " + entry.Version + " is not a JSON object.");
        }

        return schema;
    }
}
