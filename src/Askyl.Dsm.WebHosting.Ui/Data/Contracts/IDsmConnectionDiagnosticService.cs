using Askyl.Dsm.WebHosting.Ui.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Data.Results;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

/// <summary>
/// Checks whether this application can reach its DSM, and says what to fix when it cannot.
/// Anonymous by design: it is what a visitor sees when signing in is impossible.
/// </summary>
public interface IDsmConnectionDiagnosticService
{
    /// <summary>
    /// Returns the latest report, running the checks only when none exists yet.
    /// </summary>
    Task<ApiResult<DsmConnectionReport>> GetReportAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-reads the DSM settings and runs the checks again.
    /// </summary>
    Task<ApiResult<DsmConnectionReport>> RecheckAsync(CancellationToken cancellationToken = default);
}
