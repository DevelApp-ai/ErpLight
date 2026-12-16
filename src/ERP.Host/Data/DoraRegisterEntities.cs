namespace ERP.Host.Data;

/// <summary>
/// One compliance.resilience_test row (TDS v3.0 section 10.3, milestone
/// M20 part 3): one record of the DORA resilience-testing programme,
/// the fourth piece of the DORA pack deep (the ICT risk register, the
/// register of ICT services and the ICT incident fields landed with
/// M18). One row is one test execution of one scenario against one
/// module, with its outcome and the findings payload as evidence.
/// </summary>
public class ResilienceTestRow
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the test belongs to, or null for host level.</summary>
    public Guid? TenantId { get; set; }

    /// <summary>The module whose scenario was tested, e.g. "financialservices".</summary>
    public string Module { get; set; } = string.Empty;

    /// <summary>The tested scenario, e.g. "backup-restore".</summary>
    public string ScenarioName { get; set; } = string.Empty;

    /// <summary>The outcome: passed, partial or failed.</summary>
    public string Outcome { get; set; } = string.Empty;

    /// <summary>The day the test was executed.</summary>
    public DateOnly TestedOn { get; set; }

    /// <summary>The findings payload (results, gaps, follow-ups), stored as jsonb.</summary>
    public string? FindingsJson { get; set; }

    /// <summary>Who executed the test.</summary>
    public string TestedBy { get; set; } = string.Empty;

    /// <summary>UTC creation time.</summary>
    public DateTime CreatedAtUtc { get; set; }
}
