using ERP.Compliance;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The GDPR data map surface (TDS v3.0 section 10.1, milestone M18):
/// the record-of-processing inputs generated from the schema registry
/// annotations. The map is a build artifact: it is derived from the
/// active core schemas, never persisted, and regenerated on demand.
/// </summary>
public interface IDataMapService
{
    /// <summary>
    /// Generates the data map from the active core schemas in the
    /// registry (TDS v3.0 section 10.1: which fields in which modules
    /// hold which categories). Malformed annotations are refused
    /// loudly: the drift gate keeps registered schemas well-formed, so
    /// a malformed annotation is a governance failure.
    /// </summary>
    /// <exception cref="ArgumentException">A registered schema carries a malformed personal-data or retention annotation.</exception>
    Task<DataMapDocument> GenerateAsync(Guid? tenantId = null, CancellationToken cancellationToken = default);
}
