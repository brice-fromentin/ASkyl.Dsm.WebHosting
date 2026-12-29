using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Endpoints;

/// <summary>
/// The log archive's endpoint, refused exactly as the circuit gate refuses an activity: no session, DSM's refusal, no
/// answer within a login's budget, or a failed check.
/// </summary>
public partial class LogEndpointsTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    #region Constants

    static readonly string ArchiveUrl = $"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LogArchiveRoute}";

    static readonly string LoginUrl = $"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}";

    // Guards a refusal that never comes: a session check left without its budget would hang the test, not fail it
    static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(15);

    #endregion

    readonly Mock<IDsmSession> _dsmSession = new();
    readonly ManualTimeProvider _time = new();

    // The host with this test's DSM session and clock; the real ones otherwise
    HttpClient CreateClient(bool replaceSession = true)
        => factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(_time);

            if (replaceSession)
            {
                services.AddScoped(_ => _dsmSession.Object);
            }
        })).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    static void AssertRefused(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(LoginUrl, response.Headers.Location?.OriginalString);
        Assert.Null(response.Content.Headers.ContentDisposition);
    }

    [Fact]
    public async Task WithoutASession_IsRefused()
    {
        // The real DsmSession: no session cookie, so nothing to confirm with DSM
        using var client = CreateClient(replaceSession: false);

        using var response = await client.GetAsync(ArchiveUrl);

        AssertRefused(response);
    }

    [Fact]
    public async Task WhenDsmRefusesTheSession_IsRefused()
    {
        _dsmSession.Setup(session => session.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        using var client = CreateClient();

        using var response = await client.GetAsync(ArchiveUrl);

        AssertRefused(response);
    }

    [Fact]
    public async Task WhenTheSessionCheckFails_IsRefused()
    {
        _dsmSession.Setup(session => session.ValidateSessionAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("DSM restarting"));
        using var client = CreateClient();

        using var response = await client.GetAsync(ArchiveUrl);

        AssertRefused(response);
    }

    [Fact]
    public async Task WhenDsmDoesNotAnswer_IsRefusedOnceTheLoginBudgetRunsOut()
    {
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _dsmSession.Setup(session => session.ValidateSessionAsync(It.IsAny<CancellationToken>())).Returns<CancellationToken>(async cancellationToken =>
        {
            checking.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return true;
        });
        using var client = CreateClient();

        var pending = client.GetAsync(ArchiveUrl);
        await checking.Task.WaitAsync(HangGuard);
        _time.Advance(TimeSpan.FromSeconds(ApplicationConstants.DsmLoginTimeoutSeconds));
        using var response = await pending.WaitAsync(HangGuard);

        AssertRefused(response);
    }

    [Fact]
    public async Task RefusalsFromOneClientAddress_AreLoggedOncePerWindow_NotOncePerRequest()
    {
        // Anyone can ask for the archive: a line per refused request let a script rotate the sign-ins out of the log
        var log = new CapturingLogger<LogDownloadService>();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<ILogger<LogDownloadService>>(log)));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        foreach (var clientAddress in Enumerable.Repeat("192.0.2.40", 20).Append("192.0.2.41"))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ArchiveUrl);
            request.Headers.Add(ForwardedHeadersDefaults.XForwardedForHeaderName, clientAddress);
            using var response = await client.SendAsync(request);
            AssertRefused(response);
        }

        Assert.Equal(2, log.Entries.Count(entry => entry.Level >= LogLevel.Warning));
    }

    [Fact]
    public async Task WithAValidSession_StreamsAZipOfTheLogs_UncachedAndNamedWithTheTime()
    {
        _dsmSession.Setup(session => session.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var logsFolder = Path.Combine(factory.StateDirectory, LogConstants.LogsDirectoryName);
        Directory.CreateDirectory(logsFolder);
        await File.WriteAllTextAsync(Path.Combine(logsFolder, "install.log"), "installed");
        using var client = CreateClient();

        using var response = await client.GetAsync(ArchiveUrl);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Matches(ArchiveFileName(), response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? String.Empty);

        await using var archive = await ZipArchive.CreateAsync(await response.Content.ReadAsStreamAsync(), ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: null);
        var names = archive.Entries.Select(entry => entry.FullName).ToList();
        Assert.Contains("logs/install.log", names);

        // The host's own log, written as it booted
        Assert.Contains(names, name => ApplicationLogEntry().IsMatch(name));
        await using var installLog = await archive.GetEntry("logs/install.log")!.OpenAsync();
        Assert.Equal("installed", await new StreamReader(installLog).ReadToEndAsync());
    }

    [GeneratedRegex(@"^adwh-logs-\d{4}-\d{2}-\d{2}_\d{6}\.zip$")]
    private static partial Regex ArchiveFileName();

    [GeneratedRegex(@"^logs/adwh-\d{8}(_\d{3})?\.txt$")]
    private static partial Regex ApplicationLogEntry();
}
