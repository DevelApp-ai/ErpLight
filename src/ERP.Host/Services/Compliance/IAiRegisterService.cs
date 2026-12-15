using ERP.Host.Data;

namespace ERP.Host.Services.Compliance;

/// <summary>
/// The AI register surface (TDS v3.0 section 10.4, milestone M18):
/// every AI capability with its tier, transparency artifact and
/// evaluation record, so a deployer answers "which AI systems do you
/// run?" in one export. The assistant suite is designed as
/// transparency-obligation territory; prohibited capabilities are
/// refused at registration.
/// </summary>
public interface IAiRegisterService
{
    /// <summary>
    /// Registers one AI capability. The tier must be "transparency" or
    /// "high-risk"; a "prohibited" capability cannot be registered at
    /// all, because a prohibited system must never run.
    /// </summary>
    /// <exception cref="ArgumentException">Capability or tier is blank or not a known tier.</exception>
    /// <exception cref="InvalidOperationException">The tier is "prohibited", or the capability is already registered for the tenant.</exception>
    Task<AiRegisterRow> RegisterCapabilityAsync(
        string capability,
        string tier,
        string? transparencyArtifactRef,
        string? evaluationRecordJson,
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the registered AI capabilities; a tenant id lists only
    /// that tenant's capabilities.
    /// </summary>
    Task<IReadOnlyList<AiRegisterRow>> ListAsync(Guid? tenantId, CancellationToken cancellationToken = default);
}
