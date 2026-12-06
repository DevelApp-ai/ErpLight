namespace ERP.SharedKernel.Jobs;

/// <summary>
/// Status of a job ledger row (mirrors PluginJobRunner's JobStatus enum
/// exactly, including the numeric values — the PJR wire contract).
/// </summary>
public enum JobStatus
{
    /// <summary>
    /// Job has not run yet.
    /// </summary>
    Pending = 0,

    /// <summary>
    /// Job is currently running.
    /// </summary>
    Running = 1,

    /// <summary>
    /// Job has run successfully.
    /// </summary>
    Success = 2,

    /// <summary>
    /// Job has run but failed.
    /// </summary>
    Failed = 3
}
