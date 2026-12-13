using Elsa.Common.Models;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Options;
using ERP.Host.Services.Modeling;
using ERP.SharedKernel.Events;
using Microsoft.Extensions.Logging;

namespace ERP.Host.Services.Workflows;

/// <summary>
/// Outbox handler (TDS v3.0 section 6.7, milestone M17): connects the
/// decision table updated integration event from M17 part 2 to the Elsa
/// runtime. Resume first: an event for a tenant whose review workflow is
/// already blocked on the outbox bookmark resumes that instance, so one
/// review stays in flight per tenant. Otherwise a new instance starts from
/// the tenant's catalog row, falling back to the shared base row. This
/// host side handler plus the runtime client is the spike's chosen trigger
/// seam; Elsa trigger indexing was evaluated instead and is covered in the
/// spike report (docs/M17-Elsa-Spike-Report.md).
/// </summary>
public sealed class DecisionTableWorkflowTriggerHandler : IIntegrationEventHandler<DecisionTableUpdatedEvent>
{
    /// <summary>Outbox event name the review workflows wait for.</summary>
    public const string OutboxEventName = "decision-table-updated";

    private readonly IWorkflowRuntime _workflowRuntime;
    private readonly IWorkflowResumer _workflowResumer;
    private readonly ITenantWorkflowCatalog _catalog;
    private readonly ILogger<DecisionTableWorkflowTriggerHandler> _logger;

    public DecisionTableWorkflowTriggerHandler(
        IWorkflowRuntime workflowRuntime,
        IWorkflowResumer workflowResumer,
        ITenantWorkflowCatalog catalog,
        ILogger<DecisionTableWorkflowTriggerHandler> logger)
    {
        _workflowRuntime = workflowRuntime ?? throw new ArgumentNullException(nameof(workflowRuntime));
        _workflowResumer = workflowResumer ?? throw new ArgumentNullException(nameof(workflowResumer));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task HandleAsync(DecisionTableUpdatedEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var tenantId = integrationEvent.TenantId?.ToString() ?? string.Empty;
        var input = new Dictionary<string, object>
        {
            ["code"] = integrationEvent.Code,
            ["version"] = integrationEvent.Version
        };

        // Resume first: an in flight review for this tenant continues
        // instead of piling up instances. The typed overload matches the
        // bookmark the WaitOutboxEventActivity created for this event name
        // and tenant.
        var resumed = await _workflowResumer.ResumeAsync<WaitOutboxEventActivity>(
            StimulusPayload(OutboxEventName, tenantId),
            new ResumeBookmarkOptions { Input = input },
            cancellationToken);
        if (resumed.Any())
        {
            _logger.LogInformation(
                "Workflows spike: decision table {Code} v{Version} resumed {Count} in flight review instance(s) for tenant {TenantId}.",
                integrationEvent.Code, integrationEvent.Version, resumed.Count(), integrationEvent.TenantId);
            return;
        }

        // Otherwise start a new review instance from the catalog: the
        // tenant's own row when present, the shared base row as fallback.
        // The runtime resolves the definition id's latest version, so
        // versioned catalog rows need no extra selection here.
        var rows = await _catalog.ListAsync(cancellationToken);
        var row = rows.FirstOrDefault(candidate => candidate.TenantId == integrationEvent.TenantId)
            ?? rows.FirstOrDefault(candidate => candidate.TenantId is null);
        if (row is null)
        {
            _logger.LogWarning(
                "Workflows spike: no review workflow catalog row for tenant {TenantId} or the shared base; decision table {Code} event ignored.",
                integrationEvent.TenantId, integrationEvent.Code);
            return;
        }

        var client = await _workflowRuntime.CreateClientAsync();
        var result = await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(row.DefinitionId, VersionOptions.Latest),
            Input = input,
            CorrelationId = $"decision-table-review:{integrationEvent.Code}:{integrationEvent.TenantId?.ToString() ?? "shared"}"
        });

        _logger.LogInformation(
            "Workflows spike: decision table {Code} v{Version} started review instance {InstanceId} for tenant {TenantId} (definition {DefinitionId}).",
            integrationEvent.Code, integrationEvent.Version, result.WorkflowInstanceId, integrationEvent.TenantId, row.DefinitionId);
    }

    /// <summary>
    /// Builds the bookmark stimulus payload for an outbox event. Shared
    /// with the blocking activity so bookmark creation and resume compute
    /// the same stimulus hash.
    /// </summary>
    public static IDictionary<string, object> StimulusPayload(string eventName, string tenantId)
    {
        return new Dictionary<string, object>
        {
            ["EventName"] = eventName,
            ["TenantId"] = tenantId
        };
    }
}
