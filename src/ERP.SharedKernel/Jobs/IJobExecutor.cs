using DevelApp.RuntimePluggableClassFactory.Interface;

namespace ERP.SharedKernel.Jobs;

/// <summary>
/// Timed-job executor contract (TDS v2.0 §4.7, milestone M12; org decision
/// DevelApp-Repo-Global #89). This is the blessed PluginJobRunner contract
/// shape (PluginJobRunner.PluginInterface.IJobExecutor, v1.0.13) adopted by
/// ErpLight the same way Taskhandler adopted it: ErpLight hosts on net8.0
/// and cannot reference PJR's net10.0 packages, so the contract is mirrored
/// here verbatim and executors written against it are source-compatible
/// with the PJR contract. Business job executors are plugins: they are
/// registered by their module's <c>ConfigureServices</c> and dispatched by
/// the host's <see cref="JobDispatcher"/>; per the per-host-job-sources
/// rule (#89) the ErpLight job ledger is this host's own job source.
/// </summary>
public interface IJobExecutor : IPluginClass
{
    /// <summary>
    /// Executes the job and returns a status. Job data should be JSON.
    /// </summary>
    /// <param name="jobExecutionContext">The blessed execution context.</param>
    /// <param name="jobData">The job's JSON payload.</param>
    /// <returns>Success flag, returned job data (JSON) and error message.</returns>
    (bool success, string returnedJobData, string error) ExecuteJob(IJobExecutionContext jobExecutionContext, string jobData);
}
