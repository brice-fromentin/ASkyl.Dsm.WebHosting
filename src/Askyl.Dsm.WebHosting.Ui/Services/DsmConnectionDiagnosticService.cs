using System.Net.Security;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Runs the DSM connection checks in order, stopping at the first failure, and keeps the latest report.
/// </summary>
/// <param name="settings">DSM settings, reloaded at the start of every run.</param>
/// <param name="apiClient">DSM API client, for the SYNO.API.Info probe.</param>
/// <param name="certificatePolicy">The certificate policy of the DSM HTTP client, so the checklist decides as it does.</param>
public sealed partial class DsmConnectionDiagnosticService(
    IDsmSettingsService settings, DsmApiClient apiClient, DsmCertificatePolicy certificatePolicy, ILogger<DsmConnectionDiagnosticService> logger)
    : IDsmConnectionDiagnosticService, IDisposable
{
    #region Constants

    /// <summary>
    /// Per network step of the DSM diagnostic; its three steps run in sequence and must fit in a login's budget, <see cref="ApplicationConstants.DsmLoginTimeoutSeconds"/>.
    /// </summary>
    private const int DsmDiagnosticStepTimeoutSeconds = 3;

    static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(DsmDiagnosticStepTimeoutSeconds);

    #endregion

    // Replaced whole after each run, and read without the lock
    private volatile DsmConnectionReport? _report;

    private int _runsStarted;

    private readonly SemaphoreSlim _lock = new(1, 1);

    public void Dispose() => _lock.Dispose();

    /// <inheritdoc/>
    public async Task<ApiResult<DsmConnectionReport>> GetReportAsync(CancellationToken cancellationToken = default)
        => ApiResult<DsmConnectionReport>.CreateSuccess(ForAnonymousVisitor(_report ?? await RunAsync(reuseAnyReport: true)));

    /// <inheritdoc/>
    public async Task<ApiResult<DsmConnectionReport>> RecheckAsync(CancellationToken cancellationToken = default)
        => ApiResult<DsmConnectionReport>.CreateSuccess(ForAnonymousVisitor(await RunAsync(reuseAnyReport: false)));

    /// <summary>
    /// A healthy DSM needs no explanation, so an anonymous visitor learns nothing about it.
    /// </summary>
    internal static DsmConnectionReport ForAnonymousVisitor(DsmConnectionReport report)
        => report.IsHealthy ? new(true, report.CheckedAt, 0, []) : report;

    async Task<DsmConnectionReport> RunAsync(bool reuseAnyReport)
    {
        var runsBeforeWaiting = Volatile.Read(ref _runsStarted);

        // Not the caller's token: closing a tab must not cancel a run another visitor awaits; StepTimeout bounds each step
        await _lock.WaitAsync();

        try
        {
            // A run that started after this caller asked read the same file this caller would read
            if (_report is { } current && (reuseAnyReport || _runsStarted > runsBeforeWaiting))
            {
                return current;
            }

            _runsStarted++;

            var report = await RunChecksAsync();

            LogOutcome(report);
            _report = report;

            return report;
        }
        finally
        {
            _lock.Release();
        }
    }

    async Task<DsmConnectionReport> RunChecksAsync()
    {
        var checkedAt = DateTimeOffset.UtcNow;
        var results = new List<DsmConnectionCheckResult>();

        try
        {
            // Picks up a port changed in DSM; a throw (a bad ADWH_DSM_URL) lands on the first check below
            settings.Reload();

            results.Add(Result(DsmConnectionCheck.PortAnswers, await DsmConnectionChecks.ConnectAsync(settings.Server, settings.Port, StepTimeout)));

            if (LastPassed(results))
            {
                var (failure, errors, cause) = await DsmConnectionChecks.InspectCertificateAsync(settings.Server, settings.Port, certificatePolicy, StepTimeout);

                if (failure == DsmCheckFailure.NotTrusted)
                {
                    LogDsmConnectionNotTrusted(settings.Server, settings.Port, errors);
                }
                else if (cause is not null)
                {
                    LogDsmConnectionCheckCause(DsmConnectionCheck.ConnectionTrusted.ToString(), cause);
                }

                results.Add(Result(DsmConnectionCheck.ConnectionTrusted, failure));
            }

            if (LastPassed(results))
            {
                results.Add(await ProbeApiAsync());
            }
        }
        catch (Exception ex)
        {
            // Whatever a check fails to classify still ends in a report, never an error page
            var running = Enum.GetValues<DsmConnectionCheck>()[results.Count];

            LogDsmConnectionCheckThrew(running.ToString(), ex);
            results.Add(new(running, DsmCheckStatus.Failed, DsmCheckFailure.Unexpected));
        }

        results.AddRange(Enum.GetValues<DsmConnectionCheck>().Skip(results.Count).Select(check => new DsmConnectionCheckResult(check, DsmCheckStatus.Skipped)));

        return new(results.TrueForAll(result => result.Status == DsmCheckStatus.Passed), checkedAt, settings.Port, results);
    }

    async Task<DsmConnectionCheckResult> ProbeApiAsync()
    {
        using var cancellation = new CancellationTokenSource(StepTimeout);

        try
        {
            // WaitAsync bounds the await itself: a blocking DNS lookup inside HttpClient ignores its token on Linux and macOS
            var (answered, statusCode) = await apiClient.ProbeAsync(cancellation.Token).WaitAsync(cancellation.Token);

            return answered
                ? new(DsmConnectionCheck.ApiAnswers, DsmCheckStatus.Passed)
                : new(DsmConnectionCheck.ApiAnswers, DsmCheckStatus.Failed, DsmCheckFailure.UnexpectedResponse, HttpStatus: statusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException)
        {
            LogDsmConnectionCheckCause(DsmConnectionCheck.ApiAnswers.ToString(), ex);

            return new(DsmConnectionCheck.ApiAnswers, DsmCheckStatus.Failed, DsmCheckFailure.UnexpectedResponse);
        }
    }

    void LogOutcome(DsmConnectionReport report)
    {
        var failed = report.Checks.FirstOrDefault(check => check.Status == DsmCheckStatus.Failed);

        if (failed is null)
        {
            LogDsmConnectionHealthy(settings.Server, report.Port);
            return;
        }

        LogDsmConnectionFailed(failed.Check.ToString(), failed.Failure.ToString(), failed.HttpStatus, settings.Server, report.Port);
    }

    static DsmConnectionCheckResult Result(DsmConnectionCheck check, DsmCheckFailure failure)
        => new(check, failure == DsmCheckFailure.None ? DsmCheckStatus.Passed : DsmCheckStatus.Failed, failure);

    static bool LastPassed(List<DsmConnectionCheckResult> results) => results[^1].Status == DsmCheckStatus.Passed;

    #region Logging

    /// <summary>
    /// Logs that every check of the DSM connection passed.
    /// </summary>
    [LoggerMessage(EventId = 3100001, Level = LogLevel.Information, Message = "DSM connection healthy: {Host}:{Port}")]
    private partial void LogDsmConnectionHealthy(string host, int port);

    /// <summary>
    /// Logs the first failing check of the DSM connection and why it failed.
    /// </summary>
    [LoggerMessage(EventId = 3100002, Level = LogLevel.Warning, Message = "DSM connection check {Check} failed ({Failure}, HTTP status {HttpStatus}) for {Host}:{Port}")]
    private partial void LogDsmConnectionFailed(string check, string failure, int? httpStatus, string host, int port);

    /// <summary>
    /// Logs a check that threw instead of reporting a failure.
    /// </summary>
    [LoggerMessage(EventId = 3100003, Level = LogLevel.Error, Message = "DSM connection check {Check} threw")]
    private partial void LogDsmConnectionCheckThrew(string check, Exception exception);

    /// <summary>
    /// Logs why the certificate policy refused DSM's connection, which the report itself does not carry.
    /// </summary>
    [LoggerMessage(EventId = 3100004, Level = LogLevel.Warning, Message = "DSM connection not trusted on {Host}:{Port}: {SslPolicyErrors}")]
    private partial void LogDsmConnectionNotTrusted(string host, int port, SslPolicyErrors sslPolicyErrors);

    /// <summary>
    /// Logs the exception behind a failed API probe or TLS handshake, which the failure kind alone cannot tell apart.
    /// </summary>
    [LoggerMessage(EventId = 3100005, Level = LogLevel.Debug, Message = "DSM connection check {Check} failed on")]
    private partial void LogDsmConnectionCheckCause(string check, Exception exception);

    #endregion
}
