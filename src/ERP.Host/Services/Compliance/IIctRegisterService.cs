using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The ICT services register surface (TDS v3.0 section 10.3,
/// milestone M18): the DORA register of information for third-party
/// ICT services, linked to the M16 legal contract register through
/// ContractRef, with the contract clause tracking payload.
/// </summary>
public interface IIctRegisterService
{
    /// <summary>
    /// Adds one ICT third-party service. When a contract reference is
    /// given, the linked contract must exist in the M16 legal
    /// register.
    /// </summary>
    /// <exception cref="ArgumentException">Provider, description or criticality is blank.</exception>
    /// <exception cref="KeyNotFoundException">The linked contract is unknown.</exception>
    Task<IctServiceRow> AddServiceAsync(
        string provider,
        string serviceDescription,
        string criticality,
        Guid? contractRef,
        string? contractClausesJson,
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the registered ICT services; a tenant id lists only that
    /// tenant's services.
    /// </summary>
    Task<IReadOnlyList<IctServiceRow>> ListServicesAsync(
        Guid? tenantId, CancellationToken cancellationToken = default);
}
