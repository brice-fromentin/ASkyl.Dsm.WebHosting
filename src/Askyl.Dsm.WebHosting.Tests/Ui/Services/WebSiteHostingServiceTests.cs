using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.Network;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Globalization.Validators;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Tools.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TcpListener = System.Net.Sockets.TcpListener;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

[Trait("Category", "FileSystem")]
public class WebSiteHostingServiceTests : IDisposable
{
    #region Constants

    const string Account = "adwh-test-1a2b";

    const int AccountId = 1033;

    #endregion

    readonly Mock<ILoggerFactory> _loggerFactory;
    readonly Mock<ISiteKeeper> _keeper;
    readonly Mock<ISiteKeepers> _keepers;
    readonly Mock<ISiteAccountService> _accounts;
    readonly Mock<IAssemblyRuntimeDetector> _assemblyRuntimeDetector;
    readonly Localizer _localizer = new();
    readonly ManualTimeProvider _time = new();
    readonly Mock<IReverseProxyManagerService> _reverseProxyManager;
    readonly string _tempDir;
    int _folders;

    /// <summary>
    /// What <see cref="SetupAProcessPerStart"/> started, in order.
    /// </summary>
    readonly List<SiteCommand> _commands = [];

    bool _applicationsExist;

    public WebSiteHostingServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"asm_host_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _loggerFactory = new Mock<ILoggerFactory>();
        _keeper = new Mock<ISiteKeeper>();
        _keeper.SetupGet(k => k.IsReady).Returns(true);
        _keepers = new Mock<ISiteKeepers>();
        _keepers.SetupGet(k => k.IsAvailable).Returns(true);
        _keepers.Setup(k => k.Open(It.IsAny<string>())).Returns(_keeper.Object);
        _keepers.Setup(k => k.HasAccount(It.IsAny<string>())).Returns(true);
        _accounts = new Mock<ISiteAccountService>();
        _accounts.Setup(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateSuccess());
        _accounts.Setup(a => a.MoveAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateSuccess());
        _accounts.Setup(a => a.LaunchAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateSuccess());
        _accounts.Setup(a => a.RemoveAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        _assemblyRuntimeDetector = new Mock<IAssemblyRuntimeDetector>();
        _reverseProxyManager = new Mock<IReverseProxyManagerService>();

        // CreateLogger<T>() wraps factory.CreateLogger(name); an unmocked factory produces a null-backed
        // logger whose first log call throws, so hand back a real no-op logger.
        _loggerFactory.Setup(f => f.CreateLogger(It.IsAny<string>())).Returns(NullLogger.Instance);

        _reverseProxyManager.Setup(r => r.GetBackendPortsOfOtherRulesAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<int>());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    WebSiteHostingService CreateService(ILogger<WebSiteHostingService>? logger = null, ILocalizer? localizer = null)
    {
        var configService = new WebSitesConfigurationService(NullLogger<WebSitesConfigurationService>.Instance, _tempDir);
        return new WebSiteHostingService(
            logger ?? NullLogger<WebSiteHostingService>.Instance,
            _loggerFactory.Object,
            _keepers.Object,
            configService,
            _assemblyRuntimeDetector.Object,
            localizer ?? _localizer,
            _time);
    }

    /// <summary>
    /// Configuration pointing at a real file, once <see cref="SetupRunningProcess"/> has run, in a folder of its own: two
    /// sites never share one. An edit of the latest site asks for the same folder: another would restart it.
    /// </summary>
    WebSiteConfiguration CreateRunnableConfiguration(bool sameFolder = false)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_tempDir, $"site{(sameFolder ? _folders : ++_folders)}")).FullName;

        if (_applicationsExist)
        {
            File.WriteAllText(Path.Combine(folder, "MyApp.dll"), String.Empty);
        }

        return new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = folder,
            ApplicationRealPath = Path.Combine(folder, "MyApp.dll"),
            HostName = "test.local"
        };
    }

    /// <summary>
    /// Makes the runner hand back a live handle and stubs the update side effects. The handle reports itself exited once
    /// signalled, as a real process does: one stuck running would hide restart bugs.
    /// </summary>
    FakeProcessHandle SetupRunningProcess(FakeProcessHandle? process = null)
    {
        _applicationsExist = true;
        process ??= new();
        _keeper.Setup(r => r.Start(It.IsAny<SiteCommand>())).Returns(process);

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _reverseProxyManager.Setup(r => r.UpdateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _assemblyRuntimeDetector.Setup(d => d.Detect(It.IsAny<string>(), It.IsAny<IReadOnlyDictionary<string, string>>())).Returns((AssemblyRuntimeInfo?)null);

        return process;
    }

    /// <summary>
    /// As <see cref="SetupRunningProcess"/>, with a new handle at each start, as each start is a new process; the handles
    /// in their start order.
    /// </summary>
    List<FakeProcessHandle> SetupAProcessPerStart()
    {
        SetupRunningProcess();
        List<FakeProcessHandle> handles = [];

        _keeper.Setup(r => r.Start(It.IsAny<SiteCommand>())).Returns((SiteCommand command) =>
        {
            _commands.Add(command);
            handles.Add(new());

            return handles[^1];
        });

        return handles;
    }

    /// <summary>
    /// Adds a running site whose process then dies and is restarted, read as stopped in between: its cached running flag
    /// stays false while it runs again.
    /// </summary>
    async Task<Guid> AddSiteRestartedBehindItsFlagAsync(WebSiteHostingService service, List<FakeProcessHandle> handles)
    {
        var id = await AddRunningSiteAsync(service);
        handles[0].End(1);
        Assert.False((await service.GetAllWebsitesAsync()).Value!.Single().IsRunning);

        _time.AdvanceInline(TimeSpan.FromSeconds(SiteLifecycleManager.AutomaticRestartDelaySeconds));

        // The restart opens the application's file first, off this thread
        Assert.True(SpinWait.SpinUntil(() => handles.Count == 2, TimeSpan.FromSeconds(5)));
        Assert.False(handles[1].HasExited);
        return id;
    }

    /// <summary>
    /// Adds a site and returns its id; AddWebsiteAsync starts it, IsEnabled and AutoStart both defaulting to true.
    /// </summary>
    async Task<Guid> AddRunningSiteAsync(WebSiteHostingService service)
    {
        var added = await service.AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object);

        Assert.True(added.Success);
        Assert.NotNull(added.Value);
        Assert.True(added.Value.Instance.IsRunning);

        return added.Value.Instance.Id;
    }

    /// <summary>
    /// A directory where the atomic save wants to put its temporary file: every later write fails.
    /// </summary>
    void BlockTheConfigurationSave()
        => Directory.CreateDirectory(Path.Combine(_tempDir, WebSitesConfigurationService.ConfigurationFileName + WebSitesConfigurationService.ConfigurationTempExtension));

    #region GetAllWebsitesAsync

    [Fact]
    public async Task GetAllWebsitesAsync_ReturnsEmpty_WhenNone()
    {
        // Arrange
        var service = CreateService();

        // Act
        var result = await service.GetAllWebsitesAsync();

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Empty(result.Value);
    }

    #endregion

    #region StartWebsiteAsync

    [Fact]
    public async Task StartWebsiteAsync_ReturnsFailure_WhenSiteNotFound()
    {
        // Arrange
        var service = CreateService();
        var nonExistentId = Guid.NewGuid();

        // Act
        var result = await service.StartWebsiteAsync(nonExistentId, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        Assert.NotEqual(ApiErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public async Task StartWebsiteAsync_RefusesADisabledSite()
    {
        // The Start button ran a site saved as disabled, against the dialog's rule that a disabled site never starts
        SetupRunningProcess();
        var service = CreateService();
        var configuration = CreateRunnableConfiguration();
        configuration.IsEnabled = false;
        var added = await service.AddWebsiteAsync(configuration, _reverseProxyManager.Object, _accounts.Object);

        var result = await service.StartWebsiteAsync(added.Value!.Instance.Id, _accounts.Object);

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.SiteDisabled, configuration.Name], result.Message);
        _keeper.Verify(r => r.Start(It.IsAny<SiteCommand>()), Times.Never);
    }

    #endregion

    #region StopWebsiteAsync

    [Fact]
    public async Task StopWebsiteAsync_ReturnsFailure_WhenSiteNotFound()
    {
        // Arrange
        var service = CreateService();
        var nonExistentId = Guid.NewGuid();

        // Act
        var result = await service.StopWebsiteAsync(nonExistentId);

        // Assert
        Assert.False(result.Success);
        Assert.NotEqual(ApiErrorCode.None, result.ErrorCode);
    }

    #endregion

    #region RemoveWebsiteAsync

    [Fact]
    public async Task RemoveWebsiteAsync_ReturnsFailure_WhenSiteNotFound()
    {
        // Arrange
        var service = CreateService();
        var nonExistentId = Guid.NewGuid();

        // Act
        var result = await service.RemoveWebsiteAsync(nonExistentId, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        Assert.NotEqual(ApiErrorCode.None, result.ErrorCode);
    }

    #endregion

    #region UpdateWebsiteAsync

    [Fact]
    public async Task UpdateWebsiteAsync_ReturnsFailure_WhenSiteNotFound()
    {
        // Arrange
        var service = CreateService();
        var config = new WebSiteConfiguration
        {
            Id = Guid.NewGuid(),
            Name = "TestSite"
        };

        // Act
        var result = await service.UpdateWebsiteAsync(config, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        Assert.NotEqual(ApiErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_LeavesProcessRunning_WhenChangeRequiresNoRestart()
    {
        // Arrange — a rename is deliberately excluded from ConfigurationRequiresRestart, so the
        // running process must survive it untouched: no kill, no replacement process.
        var handle = SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);

        // Act
        var renamed = CreateRunnableConfiguration(sameFolder: true);
        renamed.Id = id;
        renamed.Name = "RenamedSite";

        var result = await service.UpdateWebsiteAsync(renamed, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.True(result.Success);
        _keeper.Verify(r => r.Start(It.IsAny<SiteCommand>()), Times.Once);
        Assert.Equal(0, handle.Kills);
        Assert.Equal(0, handle.GracefulShutdowns);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_WhenChangeRequiresNoRestart_ReachesTheRunningSitesManager()
    {
        // The running site's manager must take a new name and shutdown timeout, not keep those it was created with
        SetupRunningProcess();

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var renamed = CreateRunnableConfiguration(sameFolder: true);
        renamed.Id = id;
        renamed.Name = "RenamedSite";

        await service.UpdateWebsiteAsync(renamed, _reverseProxyManager.Object, _accounts.Object);
        var result = await service.StartWebsiteAsync(id, _accounts.Object);

        Assert.Equal(_localizer[LK.Error.SiteAlreadyRunning, "RenamedSite"], result.Message);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_DisablingARunningSite_StopsItWithTheEditedTimeout()
    {
        // Disabling stops the site within the same edit: before the hand-over, with the previous name and timeout
        SetupRunningProcess();
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        _loggerFactory.Setup(f => f.CreateLogger(It.Is<string>(name => name.EndsWith(nameof(SiteLifecycleManager), StringComparison.Ordinal)))).Returns(recorder);

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var disabled = CreateRunnableConfiguration(sameFolder: true);
        disabled.Id = id;
        disabled.Name = "RenamedSite";
        disabled.ProcessTimeoutSeconds = 45;
        disabled.IsEnabled = false;

        await service.UpdateWebsiteAsync(disabled, _reverseProxyManager.Object, _accounts.Object);

        Assert.Contains("Site 'RenamedSite' sent SIGTERM (timeout 45s)", recorder.Messages);
        // A stopped site costs no process
        _keeper.Verify(keeper => keeper.Dismiss(), Times.Once);
    }

    [Fact]
    public async Task StopWebsiteAsync_HandsTheCallersCancellationToTheStop()
    {
        // The token reached nothing: a caller that cancelled still waited out the site's whole stop timeout. And the kill
        // it falls back on must not report a failure when only its cleanup delay is cut short
        var handle = SetupRunningProcess(new() { IgnoresShutdown = true });
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        _loggerFactory.Setup(f => f.CreateLogger(It.Is<string>(name => name.EndsWith(nameof(SiteLifecycleManager), StringComparison.Ordinal)))).Returns(recorder);
        var service = CreateService();
        var configuration = CreateRunnableConfiguration();
        configuration.ProcessTimeoutSeconds = WebSiteConstants.MaxProcessTimeoutSeconds;
        var added = await service.AddWebsiteAsync(configuration, _reverseProxyManager.Object, _accounts.Object);

        var result = await service.StopWebsiteAsync(added.Value!.Instance.Id, new CancellationToken(canceled: true)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(result.Success);
        Assert.Equal(1, handle.Kills);
        Assert.False((await service.GetAllWebsitesAsync()).Value!.Single().IsRunning);
        Assert.DoesNotContain(recorder.Messages, message => message.StartsWith("Failed to force kill", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UpdateWebsiteAsync_RestartingDuringAStopUnderWay_StartsTheNewProcessOnceTheOldOneExited()
    {
        // A stop under way already reads as stopped: the restart must still wait for it, or the new process meets the old
        // one on the internal port
        SetupRunningProcess();
        var old = new FakeProcessHandle { IgnoresShutdown = true };
        var starts = 0;
        bool? oldExitedAtNewStart = null;
        _keeper.Setup(r => r.Start(It.IsAny<SiteCommand>())).Returns(() =>
        {
            if (++starts == 1)
            {
                return old;
            }

            oldExitedAtNewStart = old.HasExited;
            return new FakeProcessHandle();
        });

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var stopping = service.StopWebsiteAsync(id);
        await service.GetAllWebsitesAsync();
        var restarted = CreateRunnableConfiguration(sameFolder: true);
        restarted.Id = id;
        restarted.Environment = "Staging";
        var updating = service.UpdateWebsiteAsync(restarted, _reverseProxyManager.Object, _accounts.Object);
        // Time for an edit that does not wait to finish, then the old process exits
        await Task.WhenAny(updating, Task.Delay(TimeSpan.FromSeconds(1)));
        old.End(0);
        await stopping;
        var result = await updating;

        Assert.True(result.Success);
        Assert.Equal(2, starts);
        Assert.True(oldExitedAtNewStart);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_KeepsTheAssignedPort_WhateverTheClientSends()
    {
        // The port is the server's: an edit carrying another one must neither move the site nor restart it
        var handle = SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var assigned = (await service.GetAllWebsitesAsync()).Value!.Single().Configuration.InternalPort;

        var edited = CreateRunnableConfiguration(sameFolder: true);
        edited.Id = id;
        edited.InternalPort = assigned + 1;

        var result = await service.UpdateWebsiteAsync(edited, _reverseProxyManager.Object, _accounts.Object);

        Assert.True(result.Success);
        Assert.Equal(assigned, result.Value!.Instance.Configuration.InternalPort);
        _keeper.Verify(r => r.Start(It.IsAny<SiteCommand>()), Times.Once);
        Assert.Equal(0, handle.GracefulShutdowns);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingASite_KeepsItsEnvironmentVariablesInTheirOrder(bool update)
    {
        // The site dialog writes them back one per line in the order read: a save that reordered them reshuffled the field
        SetupRunningProcess();
        var service = CreateService();
        var saved = CreateRunnableConfiguration();
        saved.AdditionalEnvironmentVariables = new() { ["ZETA"] = "last letter", ["ALPHA"] = "a=b; c", ["EMPTY"] = String.Empty };
        var result = await service.AddWebsiteAsync(saved, _reverseProxyManager.Object, _accounts.Object);

        if (update)
        {
            var edited = saved.Clone();
            edited.Id = result.Value!.Instance.Id;
            edited.AdditionalEnvironmentVariables = new() { ["MIDDLE"] = "m", ["ZETA"] = "z", ["ALPHA"] = "a" };
            saved = edited;
            result = await service.UpdateWebsiteAsync(saved, _reverseProxyManager.Object, _accounts.Object);
        }

        Assert.True(result.Success, result.Message);
        // As the next start reads them: from the file
        var stored = Assert.Single(await new WebSitesConfigurationService(NullLogger<WebSitesConfigurationService>.Instance, _tempDir).GetAllSitesAsync());
        Assert.Equal([.. saved.AdditionalEnvironmentVariables], stored.AdditionalEnvironmentVariables.ToList());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavingASite_StoresACopy_NotTheCallersObject(bool update)
    {
        // The site dialog keeps the object it saved: stored as passed, what it still wrote there edited the live site
        SetupRunningProcess();
        var service = CreateService();
        var saved = CreateRunnableConfiguration();
        var result = await service.AddWebsiteAsync(saved, _reverseProxyManager.Object, _accounts.Object);

        if (update)
        {
            saved = CreateRunnableConfiguration(sameFolder: true);
            saved.Id = result.Value!.Instance.Id;
            saved.HostName = "updated.local";
            result = await service.UpdateWebsiteAsync(saved, _reverseProxyManager.Object, _accounts.Object);
        }

        var stored = saved.HostName;
        saved.HostName = "typed-after-the-save.local";

        Assert.True(result.Success, result.Message);
        Assert.Equal(stored, (await service.GetAllWebsitesAsync()).Value!.Single().Configuration.HostName);
    }

    #endregion

    #region Automatic restart

    [Fact]
    public async Task DeletingASite_RestartsNothing()
    {
        var handles = SetupAProcessPerStart();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);

        await service.RemoveWebsiteAsync(id, _reverseProxyManager.Object, _accounts.Object);
        _time.AdvanceInline(TimeSpan.FromSeconds(SiteLifecycleManager.AutomaticRestartDelaySeconds));

        Assert.Single(handles);
    }

    [Fact]
    public async Task DeletingASite_DuringItsRestartDelay_StartsItNoMore()
    {
        // Waiting out its restart, the site read as stopped and was not stopped: a DSM call longer than the delay let the
        // restart start it again, then the deletion killed it
        var handles = SetupAProcessPerStart();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                _time.AdvanceInline(TimeSpan.FromSeconds(SiteLifecycleManager.AutomaticRestartDelaySeconds));
                return Task.CompletedTask;
            });
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        handles[0].End(1);

        await service.RemoveWebsiteAsync(id, _reverseProxyManager.Object, _accounts.Object);

        Assert.Single(handles);
    }

    [Fact]
    public async Task TheHostsShutdown_RestartsNothing()
    {
        var handles = SetupAProcessPerStart();
        var service = CreateService();
        await AddRunningSiteAsync(service);

        await service.StopAsync(CancellationToken.None);
        _time.AdvanceInline(TimeSpan.FromSeconds(SiteLifecycleManager.AutomaticRestartDelaySeconds));

        Assert.Single(handles);
        // They wait for the package's return, which brings the sites back without DSM and without a session
        _keeper.Verify(keeper => keeper.Dismiss(), Times.Never);
    }

    [Fact]
    public async Task AnEditThatRestartsTheSite_RestartsNothingMore()
    {
        var handles = SetupAProcessPerStart();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var edited = CreateRunnableConfiguration(sameFolder: true);
        edited.Id = id;
        edited.Environment = "Staging";

        await service.UpdateWebsiteAsync(edited, _reverseProxyManager.Object, _accounts.Object);
        _time.AdvanceInline(TimeSpan.FromSeconds(SiteLifecycleManager.AutomaticRestartDelaySeconds));

        Assert.Equal(2, handles.Count);
    }

    [Fact]
    public async Task DeletingASite_RunningBehindAStaleFlag_StopsItGracefully()
    {
        // Read from the instance's cached flag, the delete skipped the stop of a site restarted since: killed, not stopped
        var handles = SetupAProcessPerStart();
        var service = CreateService();
        var id = await AddSiteRestartedBehindItsFlagAsync(service, handles);

        await service.RemoveWebsiteAsync(id, _reverseProxyManager.Object, _accounts.Object);

        Assert.Equal(1, handles[1].GracefulShutdowns);
    }

    [Fact]
    public async Task EditingASite_RunningBehindAStaleFlag_RestartsIt()
    {
        // Read from the cached flag, an edit that restarts the process stopped a running site for good, AutoStart off
        var handles = SetupAProcessPerStart();
        var service = CreateService();
        var id = await AddSiteRestartedBehindItsFlagAsync(service, handles);
        var edited = CreateRunnableConfiguration(sameFolder: true);
        edited.Id = id;
        edited.Environment = "Staging";
        edited.AutoStart = false;

        var result = await service.UpdateWebsiteAsync(edited, _reverseProxyManager.Object, _accounts.Object);

        Assert.Equal(1, handles[1].GracefulShutdowns);
        Assert.Equal(3, handles.Count);
        Assert.True(result.Value!.Instance.IsRunning);
    }

    [Fact]
    public async Task EditingASite_ThatDiedBehindItsFlag_ReturnsItStopped()
    {
        // The site died and its flag still says running: the edit must neither take it for running nor return it so
        var handles = SetupAProcessPerStart();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        handles[0].End(1);
        var edited = CreateRunnableConfiguration(sameFolder: true);
        edited.Id = id;
        edited.Environment = "Staging";
        edited.AutoStart = false;

        var result = await service.UpdateWebsiteAsync(edited, _reverseProxyManager.Object, _accounts.Object);

        Assert.Single(handles);
        Assert.False(result.Value!.Instance.IsRunning);
    }

    #endregion

    #region Reverse Proxy Compensation

    [Fact]
    public async Task RemoveWebsiteAsync_WhenPersistenceFails_RestoresTheReverseProxyRule()
    {
        // Arrange — the rule is deleted before the configuration is. If the write then fails the site is
        // still on disk, still in memory and still running, with nothing routing to it.
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);

        // A directory where the atomic save wants its temporary file: the write fails, the real configuration untouched.
        Directory.CreateDirectory(Path.Combine(_tempDir, WebSitesConfigurationService.ConfigurationFileName + WebSitesConfigurationService.ConfigurationTempExtension));

        _reverseProxyManager.Invocations.Clear();

        // Act
        var result = await service.RemoveWebsiteAsync(id, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        _reverseProxyManager.Verify(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Once);

        // The site survived the failed removal, so DSM has to describe it again.
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RemoveWebsiteAsync_WhenDsmRefusesToDeleteTheRule_RemovesTheSiteAndNamesTheRuleLeftBehind()
    {
        // Arrange — failing the removal would make the site impossible to delete for as long as DSM refuses; staying
        // silent left a rule nobody knew about. The removal succeeds and says which rule to delete by hand.
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DSM refused the deletion"));

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);

        // Act
        var result = await service.RemoveWebsiteAsync(id, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.True(result.Success, result.Message);
        Assert.Equal(_localizer[LK.Home.ReverseProxyRuleLeft, "https://test.local:443"], result.Message);
        Assert.Empty((await service.GetAllWebsitesAsync()).Value!);
    }

    [Fact]
    public async Task RemoveWebsiteAsync_WhenDsmDeletesTheRule_SaysNothingMore()
    {
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = CreateService();
        var result = await service.RemoveWebsiteAsync(await AddRunningSiteAsync(service), _reverseProxyManager.Object, _accounts.Object);

        Assert.True(result.Success);
        Assert.Null(result.Message);
    }

    [Fact]
    public async Task RemoveWebsiteAsync_WhenTheRuleWasNeverDeleted_DoesNotRecreateIt()
    {
        // Arrange — deletion fails, so the rule presumably stays in DSM: when persistence fails too, recreating it would
        // be a duplicate create with an unverified outcome.
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DSM refused the deletion"));

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);

        Directory.CreateDirectory(Path.Combine(_tempDir, WebSitesConfigurationService.ConfigurationFileName + WebSitesConfigurationService.ConfigurationTempExtension));

        _reverseProxyManager.Invocations.Clear();

        // Act
        var result = await service.RemoveWebsiteAsync(id, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenPersistenceFails_DeletesTheReverseProxyRuleItCreated()
    {
        // Arrange — the save fails after the rule exists in DSM, where a leftover is invisible from here.
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = CreateService();
        var configuration = CreateRunnableConfiguration();
        BlockTheConfigurationSave();

        // Act
        var result = await service.AddWebsiteAsync(configuration, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        // By value: the service keeps a copy of what it was given
        _reverseProxyManager.Verify(r => r.CreateAsync(It.Is<WebSiteConfiguration>(c => c.HostName == configuration.HostName), It.IsAny<CancellationToken>()), Times.Once);
        _reverseProxyManager.Verify(r => r.DeleteAsync(It.Is<WebSiteConfiguration>(c => c.HostName == configuration.HostName), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenPersistenceFails_LeavesARuleItDidNotCreate()
    {
        // A rule found already in place is not this add's to remove: with websites.json unreadable, the list is empty
        // and the rule found is another site's
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();
        var configuration = CreateRunnableConfiguration();
        BlockTheConfigurationSave();

        var result = await service.AddWebsiteAsync(configuration, _reverseProxyManager.Object, _accounts.Object);

        Assert.False(result.Success);
        _reverseProxyManager.Verify(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenCancelledAfterTheRuleIsCreated_StillRemovesIt()
    {
        // Arrange — cancel in the window where the rule exists and the configuration does not: persistence must observe
        // the token, and the compensating delete must not.
        SetupRunningProcess();

        using var cancellation = new CancellationTokenSource();

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Callback(cancellation.Cancel)
            .ReturnsAsync(true);
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = CreateService();
        var configuration = CreateRunnableConfiguration();

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.AddWebsiteAsync(configuration, _reverseProxyManager.Object, _accounts.Object, cancellationToken: cancellation.Token));

        _reverseProxyManager.Verify(r => r.DeleteAsync(It.Is<WebSiteConfiguration>(c => c.Name == configuration.Name), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AddWebsiteAsync_WhenAnotherSiteHasTheSameRule_IsRefusedBeforeAskingForAccess()
    {
        // DSM's rule is found by host name, ports and protocol: a second site with the same four would share it. Refused
        // first, so the user is not asked to open a folder for a site that is refused anyway
        SetupRunningProcess();

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var twin = CreateRunnableConfiguration();
        twin.Name = "Twin";
        var closed = Path.Combine(_tempDir, "closed");
        Directory.CreateDirectory(closed);
        twin.ApplicationRealPath = Path.Combine(closed, "MyApp.dll");
        File.WriteAllText(twin.ApplicationRealPath, String.Empty);
        File.SetUnixFileMode(closed, UnixFileMode.None);
        _reverseProxyManager.Invocations.Clear();

        try
        {
            var result = await service.AddWebsiteAsync(twin, _reverseProxyManager.Object, _accounts.Object);

            Assert.False(result.Success);
            Assert.Equal(_localizer[LK.Error.ReverseProxyRuleShared, "TestSite"], result.Message);
            // What the dialog shows under the host name rather than in a message box
            Assert.Equal(ApiErrorCode.AddressInUse, result.ErrorCode);
            _reverseProxyManager.VerifyNoOtherCalls();
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task UpdateWebsiteAsync_OntoAnotherSitesRule_IsRefusedBeforeAskingForAccess()
    {
        SetupRunningProcess();

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var second = CreateRunnableConfiguration();
        second.Name = "SecondSite";
        second.HostName = "second.local";

        var added = await service.AddWebsiteAsync(second, _reverseProxyManager.Object, _accounts.Object);

        var moved = CreateRunnableConfiguration();
        moved.Id = added.Value!.Instance.Id;
        moved.Name = second.Name;
        var closed = Path.Combine(_tempDir, "closed");
        Directory.CreateDirectory(closed);
        moved.ApplicationRealPath = Path.Combine(closed, "MyApp.dll");
        File.WriteAllText(moved.ApplicationRealPath, String.Empty);
        File.SetUnixFileMode(closed, UnixFileMode.None);

        try
        {
            var result = await service.UpdateWebsiteAsync(moved, _reverseProxyManager.Object, _accounts.Object);

            Assert.False(result.Success);
            Assert.Equal(_localizer[LK.Error.ReverseProxyRuleShared, "TestSite"], result.Message);
            // What the dialog shows under the host name rather than in a message box
            Assert.Equal(ApiErrorCode.AddressInUse, result.ErrorCode);
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task AddWebsiteAsync_UnderAnotherSitesName_IsRefusedBeforeAnyDsmCall()
    {
        // Refused only by the save, it reached DSM twice (rule created, then deleted) and read as "The operation failed"
        SetupRunningProcess();

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var namesake = CreateRunnableConfiguration();
        namesake.HostName = "other.local";
        _reverseProxyManager.Invocations.Clear();

        var result = await service.AddWebsiteAsync(namesake, _reverseProxyManager.Object, _accounts.Object);

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.SiteNameInUse], result.Message);
        // What the dialog shows under the name rather than in a message box
        Assert.Equal(ApiErrorCode.NameInUse, result.ErrorCode);
        _reverseProxyManager.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task UpdateWebsiteAsync_OntoAnotherSitesName_IsRefusedBeforeAnyDsmCall()
    {
        SetupRunningProcess();

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var second = CreateRunnableConfiguration();
        second.Name = "SecondSite";
        second.HostName = "second.local";

        var added = await service.AddWebsiteAsync(second, _reverseProxyManager.Object, _accounts.Object);

        var renamed = CreateRunnableConfiguration();
        renamed.Id = added.Value!.Instance.Id;
        renamed.HostName = second.HostName;
        _reverseProxyManager.Invocations.Clear();

        var result = await service.UpdateWebsiteAsync(renamed, _reverseProxyManager.Object, _accounts.Object);

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.SiteNameInUse], result.Message);
        Assert.Equal(ApiErrorCode.NameInUse, result.ErrorCode);
        _reverseProxyManager.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(WebSiteConstants.DefaultPublicPort, "test.local", ProtocolType.HTTPS, false)]
    [InlineData(WebSiteConstants.DefaultPublicPort, "TEST.local", ProtocolType.HTTPS, false)]
    [InlineData(8443, "test.local", ProtocolType.HTTPS, true)]
    [InlineData(WebSiteConstants.DefaultPublicPort, "other.local", ProtocolType.HTTPS, true)]
    [InlineData(WebSiteConstants.DefaultPublicPort, "test.local", ProtocolType.HTTP, true)]
    public async Task UpdateWebsiteAsync_RefusesOnlyTheAddressOfAnotherSite(int publicPort, string hostName, ProtocolType protocol, bool accepted)
    {
        SetupRunningProcess();

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var second = CreateRunnableConfiguration();
        second.Name = "SecondSite";
        second.PublicPort = 9443;
        second.HostName = "second.local";
        second.Protocol = ProtocolType.HTTP;

        var added = await service.AddWebsiteAsync(second, _reverseProxyManager.Object, _accounts.Object);

        var moved = CreateRunnableConfiguration();
        moved.Id = added.Value!.Instance.Id;
        moved.Name = second.Name;
        moved.PublicPort = publicPort;
        moved.HostName = hostName;
        moved.Protocol = protocol;

        var result = await service.UpdateWebsiteAsync(moved, _reverseProxyManager.Object, _accounts.Object);

        Assert.Equal(accepted, result.Success);
        _reverseProxyManager.Verify(
            r => r.UpdateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()),
            accepted ? Times.Once : Times.Never);
    }

    [Fact]
    public async Task AddWebsiteAsync_TwoAtOnceWithTheSameAddress_AddsOnlyOne()
    {
        // Two tabs: DSM calls and persistence lie between the check and the site's arrival in the list
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(200);

                return true;
            });

        var service = CreateService();
        var twin = CreateRunnableConfiguration();
        twin.Name = "Twin";

        var results = await Task.WhenAll(service.AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object), service.AddWebsiteAsync(twin, _reverseProxyManager.Object, _accounts.Object));

        Assert.Single(results, result => result.Success);
    }

    [Fact]
    public async Task AddWebsiteAsync_CarryingAnExistingSitesId_IsStillChecked()
    {
        // The id of a new site comes from the client and is replaced on saving: it must not exempt anything
        SetupRunningProcess();

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var twin = CreateRunnableConfiguration();
        twin.Id = id;
        twin.Name = "Twin";

        var result = await service.AddWebsiteAsync(twin, _reverseProxyManager.Object, _accounts.Object);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task RemoveWebsiteAsync_DuringAnEditOfItsAddress_LeavesNoRuleBehind()
    {
        // The removal deletes the rule of the address the site has when it runs: during an edit, DSM's rule may
        // already have moved
        SetupRunningProcess();

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        string? ruleHost = CreateRunnableConfiguration().HostName;

        _reverseProxyManager.Setup(r => r.UpdateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns<WebSiteConfiguration, WebSiteConfiguration, CancellationToken>(async (previous, next, _) =>
            {
                ruleHost = previous.HostName == ruleHost ? next.HostName : ruleHost;
                await Task.Delay(200);
            });
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Callback<WebSiteConfiguration, CancellationToken>((site, _) => ruleHost = site.HostName == ruleHost ? null : ruleHost)
            .Returns(Task.CompletedTask);

        var moved = CreateRunnableConfiguration();
        moved.Id = id;
        moved.HostName = "moved.local";

        await Task.WhenAll(service.UpdateWebsiteAsync(moved, _reverseProxyManager.Object, _accounts.Object), service.RemoveWebsiteAsync(id, _reverseProxyManager.Object, _accounts.Object));

        Assert.Null(ruleHost);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_OntoTheAddressOfASiteBeingAdded_IsRefused()
    {
        SetupRunningProcess();

        var service = CreateService();
        var other = CreateRunnableConfiguration();
        other.Name = "Other";
        other.HostName = "other.local";
        var added = await service.AddWebsiteAsync(other, _reverseProxyManager.Object, _accounts.Object);

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(200);

                return true;
            });

        var moved = CreateRunnableConfiguration();
        moved.Id = added.Value!.Instance.Id;
        moved.Name = other.Name;

        var results = await Task.WhenAll(service.AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object), service.UpdateWebsiteAsync(moved, _reverseProxyManager.Object, _accounts.Object));

        Assert.Single(results, result => result.Success);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_WhenPersistenceFails_RestoresThePreviousReverseProxyRule()
    {
        // Arrange — two sites, then rename the second while the save fails, DSM being already pointed at the new
        // configuration by then.
        SetupRunningProcess();

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var second = CreateRunnableConfiguration();
        second.Name = "SecondSite";
        second.HostName = "second.local";

        var added = await service.AddWebsiteAsync(second, _reverseProxyManager.Object, _accounts.Object);

        Assert.True(added.Success);

        var renamed = CreateRunnableConfiguration();
        renamed.Id = added.Value!.Instance.Id;
        renamed.Name = "RenamedSite";
        renamed.HostName = "second.local";

        BlockTheConfigurationSave();
        _reverseProxyManager.Invocations.Clear();

        // Act
        var result = await service.UpdateWebsiteAsync(renamed, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        _reverseProxyManager.Verify(
            r => r.UpdateAsync(It.Is<WebSiteConfiguration>(c => c.Name == second.Name), It.Is<WebSiteConfiguration>(c => c.Name == renamed.Name), It.IsAny<CancellationToken>()),
            Times.Once);

        // DSM must end up describing what is on disk, which is still the site under its own name.
        _reverseProxyManager.Verify(
            r => r.UpdateAsync(It.Is<WebSiteConfiguration>(c => c.Name == renamed.Name), It.Is<WebSiteConfiguration>(c => c.Name == "SecondSite"), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Site Accounts

    [Fact]
    public async Task AddWebsiteAsync_WhenTheAccountCannotBePrepared_LeavesNothingBehind()
    {
        SetupRunningProcess();
        _accounts.Setup(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateFailure("DSM said no"));
        var service = CreateService();

        var result = await service.AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object);

        Assert.Equal("DSM said no", result.Message);
        Assert.Empty((await service.GetAllWebsitesAsync()).Value!);
        _accounts.Verify(a => a.RemoveAsync(It.IsAny<WebSiteConfiguration>(), CancellationToken.None), Times.Once);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SavingASite_TakesNoAccountFromTheClient()
    {
        // The account names what the site may read and write, and what a removal deletes in DSM
        SetupRunningProcess();
        var service = CreateService();
        var site = CreateRunnableConfiguration();
        site.Account = "admin";

        var added = await service.AddWebsiteAsync(site, _reverseProxyManager.Object, _accounts.Object);
        var assigned = added.Value!.Instance.Configuration.Account;
        site.Id = added.Value!.Instance.Id;
        var updated = await service.UpdateWebsiteAsync(site, _reverseProxyManager.Object, _accounts.Object);

        Assert.True(updated.Success);
        Assert.StartsWith(SiteAccountService.AccountPrefix, assigned, StringComparison.Ordinal);
        Assert.Equal(assigned, updated.Value!.Instance.Configuration.Account);
        _accounts.Verify(a => a.PrepareAsync(It.Is<WebSiteConfiguration>(c => c.Account == "admin"), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddWebsiteAsync_OutsideDsm_SavesTheSite_WithoutLookingForItsFile()
    {
        _keepers.SetupGet(k => k.IsAvailable).Returns(false);
        var configuration = CreateRunnableConfiguration();
        configuration.ApplicationRealPath = $"/volume1/{Guid.NewGuid():N}/App.dll";
        using var thrown = new ThrownExceptions(configuration.ApplicationRealPath);

        var result = await CreateService().AddWebsiteAsync(configuration, _reverseProxyManager.Object, _accounts.Object);

        Assert.True(result.Success, result.Message);
        Assert.Empty(thrown.Seen);
    }

    [Theory]
    [InlineData("")]
    [InlineData("inside")]
    public async Task AddWebsiteAsync_InAnotherSitesFolder_OrInsideIt_IsRefusedBeforeAnyDsmCall(string subfolder)
    {
        // Each site writes in its folder, and must not write in another's
        SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        _accounts.Invocations.Clear();
        var second = CreateRunnableConfiguration(sameFolder: true);
        // A new site's id is the client's: the other site's own hides nothing
        second.Id = id;
        second.Name = "SecondSite";
        second.HostName = "second.local";
        second.ApplicationRealPath = Path.Combine(second.ApplicationPath, subfolder, "Other.dll");

        var result = await service.AddWebsiteAsync(second, _reverseProxyManager.Object, _accounts.Object);

        Assert.Equal(_localizer[LK.Error.SiteFolderShared, "TestSite"], result.Message);
        _accounts.Verify(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateWebsiteAsync_MovingTheApplication_StopsTheSiteFirst_AndPutsAllBackWhenTheEditFails(bool succeeds)
    {
        // Its account loses the previous folder: the running site could no longer write in it, whatever DSM then answered
        var handles = SetupAProcessPerStart();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var previousPath = (await service.GetAllWebsitesAsync()).Value!.Single().Configuration.ApplicationRealPath;
        var moved = CreateRunnableConfiguration();
        moved.Id = id;
        List<(string From, string To, bool WasRunning)> moves = [];
        _accounts.Setup(a => a.MoveAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Callback((WebSiteConfiguration from, WebSiteConfiguration to, CancellationToken _) => moves.Add((from.ApplicationRealPath, to.ApplicationRealPath, handles.Any(handle => !handle.HasExited))))
            .ReturnsAsync(ApiResult.CreateSuccess());

        if (!succeeds)
        {
            _reverseProxyManager.Setup(r => r.UpdateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("DSM said no"));
        }

        var result = await service.UpdateWebsiteAsync(moved, _reverseProxyManager.Object, _accounts.Object);

        Assert.Equal(succeeds, result.Success);
        Assert.Equal(succeeds ? [(previousPath, moved.ApplicationRealPath, false)] : [(previousPath, moved.ApplicationRealPath, false), (moved.ApplicationRealPath, previousPath, false)], moves);
        // Its keeper is still there: no session is needed, and DSM is not asked for another
        Assert.Equal(2, handles.Count);
        Assert.False(handles[1].HasExited);
        _keeper.Verify(k => k.Dismiss(), Times.Never);
        Assert.Equal(succeeds ? moved.ApplicationRealPath : previousPath, _commands[^1].Application);
        _accounts.Verify(a => a.RemoveAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartingOrSavingASite_GivesItsAccountBackWhatItLost()
    {
        // An application deployed by replacing its folder is closed to its site: DSM's permissions went with the old one
        SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        await service.StopWebsiteAsync(id);
        _accounts.Invocations.Clear();

        Assert.True((await service.StartWebsiteAsync(id, _accounts.Object)).Success);
        _accounts.Verify(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Once);

        var saved = CreateRunnableConfiguration(sameFolder: true);
        saved.Id = id;
        Assert.True((await service.UpdateWebsiteAsync(saved, _reverseProxyManager.Object, _accounts.Object)).Success);
        _accounts.Verify(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _accounts.Verify(a => a.MoveAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ARunningSiteWhoseAccountIsGone_StopsWithItsKeeper_AndStartsAgain(bool save, bool prepared)
    {
        // Deleted in DSM, the account is made again with a new folder: the keeper left at the old one's pipes was heard by nobody
        var handles = SetupAProcessPerStart();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        _keepers.Setup(k => k.HasAccount(It.IsAny<string>())).Returns(false);
        bool? ran = null;
        _accounts.Setup(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Callback(() => ran = !handles[0].HasExited)
            .ReturnsAsync(prepared ? ApiResult.CreateSuccess() : ApiResult.CreateFailure("DSM said no"));
        var saved = CreateRunnableConfiguration(sameFolder: true);
        saved.Id = id;
        saved.AutoStart = false;

        var succeeded = save
            ? (await service.UpdateWebsiteAsync(saved, _reverseProxyManager.Object, _accounts.Object)).Success
            : (await service.StartWebsiteAsync(id, _accounts.Object)).Success;

        Assert.Equal(prepared, succeeded);
        Assert.False(ran);
        _keeper.Verify(k => k.Dismiss(), Times.Once);
        Assert.Equal(2, handles.Count);
        Assert.False(handles[1].HasExited);
    }

    [Fact]
    public async Task ASiteWhoseFolderIsGone_CanStillBeDisabled()
    {
        SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        _accounts.Setup(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateFailure("not there"));
        var disabled = CreateRunnableConfiguration(sameFolder: true);
        disabled.Id = id;
        disabled.IsEnabled = false;

        Assert.True((await service.UpdateWebsiteAsync(disabled, _reverseProxyManager.Object, _accounts.Object)).Success);

        var site = (await service.GetAllWebsitesAsync()).Value!.Single();
        Assert.False(site.IsRunning);
        Assert.False(site.Configuration.IsEnabled);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task ASiteWhoseFolderWasReplaced_CanStillBeDisabled()
    {
        // The new folder has none of the permissions DSM gave the old one: closed to the package until the next start
        SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var disabled = CreateRunnableConfiguration(sameFolder: true);
        disabled.Id = id;
        disabled.IsEnabled = false;
        var folder = Path.GetDirectoryName(disabled.ApplicationRealPath)!;
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.None);

        try
        {
            Assert.True((await service.UpdateWebsiteAsync(disabled, _reverseProxyManager.Object, _accounts.Object)).Success);
        }
        finally
        {
            File.SetUnixFileMode(folder, mode);
        }

        Assert.False((await service.GetAllWebsitesAsync()).Value!.Single().Configuration.IsEnabled);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [UnsupportedOSPlatform("windows")]
    public async Task ASave_RefusesAFolderClosedToThePackage_ForASiteThatMovesOrRuns(bool moves, bool enabled)
    {
        SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var edited = CreateRunnableConfiguration(sameFolder: !moves);
        edited.Id = id;
        edited.IsEnabled = enabled;
        var folder = Path.GetDirectoryName(edited.ApplicationRealPath)!;
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.None);

        try
        {
            var result = await service.UpdateWebsiteAsync(edited, _reverseProxyManager.Object, _accounts.Object);

            Assert.Equal(_localizer[LK.Error.ApplicationNotReadable, edited.ApplicationPath], result.Message);
        }
        finally
        {
            File.SetUnixFileMode(folder, mode);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAccountThatCannotBePrepared_IsTheAnswerOfAStartOrASave(bool start)
    {
        SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        await service.StopWebsiteAsync(id);
        _accounts.Setup(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateFailure("DSM said no"));
        var saved = CreateRunnableConfiguration(sameFolder: true);
        saved.Id = id;
        saved.Name = "RenamedSite";

        var message = start
            ? (await service.StartWebsiteAsync(id, _accounts.Object)).Message
            : (await service.UpdateWebsiteAsync(saved, _reverseProxyManager.Object, _accounts.Object)).Message;

        Assert.Equal("DSM said no", message);
        var site = (await service.GetAllWebsitesAsync()).Value!.Single();
        Assert.False(site.IsRunning);
        Assert.Equal("TestSite", site.Configuration.Name);
    }

    [Fact]
    public async Task ASiteAddedWithoutAStart_ListensForItsKeeper()
    {
        // The start of another site brings its keeper all the same, which once waited for ever
        SetupRunningProcess();
        var service = CreateService();
        var site = CreateRunnableConfiguration();
        site.AutoStart = false;

        Assert.True((await service.AddWebsiteAsync(site, _reverseProxyManager.Object, _accounts.Object)).Success);

        Assert.True(SpinWait.SpinUntil(() => _keeper.Invocations.Any(call => call.Method.Name == nameof(ISiteKeeper.Dismiss)), TimeSpan.FromSeconds(5)));
        _keeper.Verify(k => k.Start(It.IsAny<SiteCommand>()), Times.Never);
    }

    [Fact]
    public async Task StartWebsiteAsync_WaitsForAnEditInProgress()
    {
        // A start prepares the account, and would write over the permissions the edit is moving
        SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        await service.StopWebsiteAsync(id);
        var moving = new TaskCompletionSource<ApiResult>();
        _accounts.Setup(a => a.MoveAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).Returns(moving.Task);
        var moved = CreateRunnableConfiguration();
        moved.Id = id;
        moved.AutoStart = false;

        var edit = service.UpdateWebsiteAsync(moved, _reverseProxyManager.Object, _accounts.Object);
        var start = service.StartWebsiteAsync(id, _accounts.Object);

        await Task.Delay(200);
        Assert.False(start.IsCompleted);

        moving.SetResult(ApiResult.CreateSuccess());
        Assert.True((await edit).Success);
        await start;
    }

    [Fact]
    public async Task RemoveWebsiteAsync_RemovesTheAccountLast_AndNamesOneDsmKept()
    {
        SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var account = (await service.GetAllWebsitesAsync()).Value!.Single().Configuration.Account;
        var known = -1;
        _accounts.Setup(a => a.RemoveAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                known = service.GetAllWebsitesAsync().Result.Value!.Count;
                // Its pipes are in the folder about to go
                _keeper.Verify(keeper => keeper.Dispose(), Times.Once);
            })
            .ReturnsAsync(false);

        var result = await service.RemoveWebsiteAsync(id, _reverseProxyManager.Object, _accounts.Object);

        Assert.True(result.Success);
        Assert.Equal(0, known);
        Assert.Contains(_localizer[LK.Home.SiteAccountLeft, account], result.Message, StringComparison.Ordinal);
    }

    #endregion

    #region Port Assignment

    [Fact]
    public async Task AddWebsiteAsync_AssignsAPortOfThePackagesRange_BeforeAskingDsm()
    {
        SetupRunningProcess();
        var sentToDsm = new List<int>();
        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Callback<WebSiteConfiguration, CancellationToken>((configuration, _) => sentToDsm.Add(configuration.InternalPort))
            .ReturnsAsync(true);

        var service = CreateService();
        var first = CreateRunnableConfiguration();
        first.InternalPort = 5001;
        var second = CreateRunnableConfiguration();
        second.Name = "SecondSite";
        second.HostName = "second.local";

        var firstPort = (await service.AddWebsiteAsync(first, _reverseProxyManager.Object, _accounts.Object)).Value!.Instance.Configuration.InternalPort;
        var secondPort = (await service.AddWebsiteAsync(second, _reverseProxyManager.Object, _accounts.Object)).Value!.Instance.Configuration.InternalPort;

        Assert.InRange(firstPort, WebSiteHostingService.FirstSitePort, WebSiteConstants.ReservedPortLast);
        Assert.InRange(secondPort, WebSiteHostingService.FirstSitePort, WebSiteConstants.ReservedPortLast);
        Assert.NotEqual(firstPort, secondPort);
        // Read when DSM is called: the rule must point at the assigned port, never at the client's
        Assert.Equal([firstPort, secondPort], sentToDsm);
    }

    [Fact]
    public async Task AddWebsiteAsync_SkipsAPortAnotherProgramListensOn()
    {
        SetupRunningProcess();

        var service = CreateService();
        using var busy = ListenOnTheNextFreeSitePort();

        var added = await service.AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object);

        Assert.True(added.Success, added.Message);
        Assert.NotEqual(((IPEndPoint)busy.LocalEndpoint).Port, added.Value!.Instance.Configuration.InternalPort);
    }

    [Fact]
    public async Task AddWebsiteAsync_SkipsThePortsOtherRulesForwardTo()
    {
        // Left by an uninstall, or made in DSM: given one of their ports, the site would answer their host names too
        SetupRunningProcess();
        var forwarded = new HashSet<int> { WebSiteHostingService.FirstSitePort, WebSiteHostingService.FirstSitePort + 1 };
        _reverseProxyManager.Setup(r => r.GetBackendPortsOfOtherRulesAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(forwarded);

        var added = await CreateService().AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object);

        Assert.True(added.Success, added.Message);
        Assert.DoesNotContain(added.Value!.Instance.Configuration.InternalPort, forwarded);
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenTheConfigurationCannotBeRead_TouchesNoRule()
    {
        // Unreadable, it hides its sites: a rule at the new site's address may be one of theirs, and must stay as it is
        SetupRunningProcess();
        await File.WriteAllTextAsync(Path.Combine(_tempDir, WebSitesConfigurationService.ConfigurationFileName), "{ not json");

        var result = await CreateService().AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object);

        Assert.Equal(_localizer[LK.Error.SitesNotLoaded], result.Message);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
        _reverseProxyManager.Verify(r => r.UpdateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartAsync_WithAKeeperAlreadyWaiting_StartsTheSite_OrSendsTheKeeperAwayWhenItIsToStayStopped(bool autoStart)
    {
        // The package restarted, its sites' keepers did not: they report as soon as their pipes open
        SetupRunningProcess();
        var site = CreateRunnableConfiguration();
        site.AutoStart = autoStart;
        site.Account = Account;
        await new WebSitesConfigurationService(NullLogger<WebSitesConfigurationService>.Instance, _tempDir).AddSiteAsync(site);

        await CreateService().StartAsync(CancellationToken.None);

        Assert.True(SpinWait.SpinUntil(() => _keeper.Invocations.Any(call => call.Method.Name is nameof(ISiteKeeper.Start) or nameof(ISiteKeeper.Dismiss)), TimeSpan.FromSeconds(5)));
        _keeper.Verify(k => k.Start(It.IsAny<SiteCommand>()), autoStart ? Times.Once : Times.Never);
        _keeper.Verify(k => k.Dismiss(), autoStart ? Times.Never : Times.Once);
    }

    [Fact]
    public async Task StartAsync_ASiteAutostartCannotStart_IsLoggedByName_NeverByItsLocalizedMessage()
    {
        // The browser's language, or the system's, would otherwise decide the language of the log
        const string localized = "«texte localisé»";
        var localizer = new Mock<ILocalizer>();
        localizer.Setup(l => l[LK.Error.ApplicationBinaryNotFound, It.IsAny<object>()]).Returns(localized);
        var site = CreateRunnableConfiguration();
        site.ApplicationRealPath = Path.Combine(_tempDir, "Missing.dll");
        await new WebSitesConfigurationService(NullLogger<WebSitesConfigurationService>.Instance, _tempDir).AddSiteAsync(site);
        var logger = new CapturingLogger<WebSiteHostingService>();

        var service = CreateService(logger, localizer.Object);
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(site.Name, StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message => message.Contains(localized, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenTheRuleCannotBeCreated_LogsNoLocalizedMessage()
    {
        const string localized = "«texte localisé»";
        var localizer = new Mock<ILocalizer>();
        localizer.Setup(l => l[LK.Error.OperationFailed]).Returns(localized);
        localizer.Setup(l => l[LK.Error.FailedToCreateReverseProxy, It.IsAny<object>()]).Returns(localized);
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DSM refused"));
        var logger = new CapturingLogger<WebSiteHostingService>();

        var result = await CreateService(logger, localizer.Object).AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object);

        Assert.False(result.Success);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error);
        Assert.DoesNotContain(logger.Messages, message => message.Contains(localized, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AddWebsiteAsync_AfterAStartThatLoadedEverySite_IsAccepted()
    {
        // The guard runs in front of every add: a startup that left a saved site out would refuse them all
        SetupRunningProcess();
        await new WebSitesConfigurationService(NullLogger<WebSitesConfigurationService>.Instance, _tempDir).AddSiteAsync(CreateRunnableConfiguration());

        var service = CreateService();
        await service.StartAsync(CancellationToken.None);

        try
        {
            var second = CreateRunnableConfiguration();
            second.Name = "SecondSite";
            second.HostName = "second.local";

            var added = await service.AddWebsiteAsync(second, _reverseProxyManager.Object, _accounts.Object);

            Assert.True(added.Success, added.Message);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AddWebsiteAsync_WhenTheConfigurationHoldsSitesNotLoaded_IsRefusedBeforeAnyOtherCheck()
    {
        // Repaired after a startup that could not read it: its sites are on disk but unknown here, their rules included.
        // Refused before the readability check, which would otherwise have the user grant folder access for nothing
        SetupRunningProcess();
        var saved = CreateRunnableConfiguration();
        await new WebSitesConfigurationService(NullLogger<WebSitesConfigurationService>.Instance, _tempDir).AddSiteAsync(saved);

        var unreadable = Path.Combine(_tempDir, "Unreadable.dll");
        await File.WriteAllTextAsync(unreadable, String.Empty);
        File.SetUnixFileMode(unreadable, UnixFileMode.None);

        // Root reads it anyway: the readability check would pass and this test would prove nothing
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(unreadable));

        var newcomer = CreateRunnableConfiguration();
        newcomer.Name = "Newcomer";
        newcomer.ApplicationRealPath = unreadable;

        var result = await CreateService().AddWebsiteAsync(newcomer, _reverseProxyManager.Object, _accounts.Object);

        Assert.Equal(_localizer[LK.Error.SitesNotLoaded], result.Message);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenEveryPortOfTheRangeIsTaken_IsRefusedBeforeAskingDsm()
    {
        SetupRunningProcess();

        var service = CreateService();
        var ports = new HashSet<int>();
        ApiResult<SavedWebSite> result;

        // Fills the range: a port another program holds on this machine only ends it sooner
        do
        {
            var site = CreateRunnableConfiguration();
            site.Name = $"Site{ports.Count}";
            site.HostName = $"site{ports.Count}.local";
            result = await service.AddWebsiteAsync(site, _reverseProxyManager.Object, _accounts.Object);

            if (result.Success)
            {
                var port = result.Value!.Instance.Configuration.InternalPort;
                Assert.InRange(port, WebSiteHostingService.FirstSitePort, WebSiteConstants.ReservedPortLast);
                Assert.True(ports.Add(port), $"port {port} assigned twice");
            }
        }
        while (result.Success);

        Assert.Equal(_localizer[LK.Error.NoFreeInternalPort], result.Message);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Exactly(ports.Count));
    }

    [Fact]
    public void FirstFreeSitePort_SkipsHeldPorts_AndIsZeroOnceTheRangeIsFull()
    {
        var everySitePort = Enumerable.Range(WebSiteHostingService.FirstSitePort, WebSiteConstants.ReservedPortLast - WebSiteHostingService.FirstSitePort + 1).ToHashSet();

        Assert.Equal(WebSiteHostingService.FirstSitePort, WebSiteHostingService.FirstFreeSitePort(new HashSet<int> { WebSiteConstants.ReservedPortFirst }));
        Assert.Equal(WebSiteHostingService.FirstSitePort + 2, WebSiteHostingService.FirstFreeSitePort(new HashSet<int> { WebSiteHostingService.FirstSitePort, WebSiteHostingService.FirstSitePort + 1 }));
        Assert.Equal(WebSiteConstants.ReservedPortLast, WebSiteHostingService.FirstFreeSitePort(everySitePort.Where(port => port != WebSiteConstants.ReservedPortLast).ToHashSet()));
        Assert.Equal(0, WebSiteHostingService.FirstFreeSitePort(everySitePort));
    }

    /// <summary>
    /// A real listener on the port the next site would get, as another program on the NAS would hold it.
    /// </summary>
    private static TcpListener ListenOnTheNextFreeSitePort()
    {
        var listening = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(endpoint => endpoint.Port).ToHashSet();
        var listener = new TcpListener(IPAddress.Loopback, WebSiteHostingService.FirstFreeSitePort(listening));
        listener.Start();

        return listener;
    }

    #endregion

    #region AddWebsiteAsync - Validation

    [Fact]
    public async Task AddWebsiteAsync_RejectsInvalidConfiguration_WithoutSideEffects()
    {
        // Arrange — the service itself must refuse invalid input, before touching permissions or the proxy.
        var service = CreateService();
        var config = CreateRunnableConfiguration();
        config.Name = String.Empty;
        config.HostName = "not a valid host name";

        // Act
        var result = await service.AddWebsiteAsync(config, _reverseProxyManager.Object, _accounts.Object);

        // Assert — compared against the configuration's own rules rather than a literal, so the
        // assertion holds under any culture and proves the message came from those rules.
        var expected = config.Validate(new(config)).ToMessage();

        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // The package runs on Linux only; Windows has no Unix file mode to close the folder with
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AddWebsiteAsync_RefusesAnApplicationThisProcessCannotRead_WithoutSideEffects()
    {
        // Arrange — a folder this process may not enter, as one DSM did not open to the package after all
        var service = CreateService();
        var config = CreateRunnableConfiguration();
        var closed = Path.Combine(_tempDir, "closed");
        Directory.CreateDirectory(closed);
        config.ApplicationRealPath = Path.Combine(closed, "MyApp.dll");
        File.WriteAllText(config.ApplicationRealPath, String.Empty);
        File.SetUnixFileMode(closed, UnixFileMode.None);

        try
        {
            // The precondition the scenario needs: under root, the mode would not close the folder
            Assert.Throws<UnauthorizedAccessException>(() => File.OpenRead(config.ApplicationRealPath).Dispose());

            // Act
            var result = await service.AddWebsiteAsync(config, _reverseProxyManager.Object, _accounts.Object);

            // Assert — refused before the reverse-proxy rule, and the account just made for it goes: nothing is left behind
            Assert.False(result.Success);
            Assert.Equal(_localizer[LK.Error.ApplicationNotReadable, config.ApplicationPath], result.Message);
            _accounts.Verify(a => a.RemoveAsync(It.Is<WebSiteConfiguration>(site => site.Account.StartsWith(SiteAccountService.AccountPrefix)), CancellationToken.None), Times.Once);
            _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        finally
        {
            // Reopened so Dispose can delete the temporary directory
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Theory]
    [InlineData(300, LK.Validation.EnvVarKeyTooLong)]
    [InlineData(0, LK.Validation.EnvVarKeyRequired)]
    public async Task AddWebsiteAsync_ReturnsFailure_WhenEnvVarKeyIsEmptyOrTooLong(int keyLength, string resourceKey)
    {
        // Arrange
        var service = CreateService();
        var key = new string('A', keyLength);
        var config = new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = "/volume1/web",
            ApplicationRealPath = "/volume1/web/app.dll",
            HostName = "test.local",
            AdditionalEnvironmentVariables = new Dictionary<string, string> { [key] = "value" }
        };

        // Act
        var result = await service.AddWebsiteAsync(config, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        Assert.Equal(_localizer[resourceKey, key, WebSiteConfiguration.EnvVarKeyMaxLength], result.Message);
    }

    [Fact]
    public async Task AddWebsiteAsync_ReturnsFailure_WhenEnvVarValueTooLong()
    {
        // Arrange
        var service = CreateService();
        var longValue = new string('B', 10001);
        var config = new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = "/volume1/web",
            ApplicationRealPath = "/volume1/web/app.dll",
            HostName = "test.local",
            AdditionalEnvironmentVariables = new Dictionary<string, string> { ["KEY"] = longValue }
        };

        // Act
        var result = await service.AddWebsiteAsync(config, _reverseProxyManager.Object, _accounts.Object);

        // Assert
        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Validation.EnvVarValueTooLong, "KEY", WebSiteConfiguration.EnvVarValueMaxLength], result.Message);
    }

    public static TheoryData<AssemblyRuntimeInfo?, RuntimeWarning> RuntimeDetections => new()
    {
        // Nothing detected
        { null, RuntimeWarning.DetectionFailed },
        // A framework installed
        { new AssemblyRuntimeInfo("8.0", true), RuntimeWarning.None },
        // A framework missing: a success all the same, the site is saved
        { new AssemblyRuntimeInfo("9.0", false), RuntimeWarning.FrameworkMissing },
    };

    [Theory]
    [MemberData(nameof(RuntimeDetections))]
    public async Task AddWebsiteAsync_SavesTheSite_WithTheRuntimeWarningOfItsDetection(AssemblyRuntimeInfo? detection, RuntimeWarning warning)
    {
        // Arrange
        var service = CreateService();
        var config = new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = "/volume1/web/app",
            ApplicationRealPath = "/volume1/web/app/MyApp.dll",
            HostName = "test.local",
            AdditionalEnvironmentVariables = new() { [AssemblyRuntimeDetector.RollForwardVariable] = "Major" }
        };

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        // Under the saved site's variables, whose DOTNET_ROLL_FORWARD .NET applies
        _assemblyRuntimeDetector.Setup(d => d.Detect(config.ApplicationRealPath, It.Is<IReadOnlyDictionary<string, string>>(e => e.GetValueOrDefault(AssemblyRuntimeDetector.RollForwardVariable) == "Major")))
            .Returns(detection);

        // Act
        var result = await service.AddWebsiteAsync(config, _reverseProxyManager.Object, _accounts.Object);

        // Assert: the warning is what the dialog acts on
        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Equal("TestSite", result.Value.Instance.Configuration.Name);
        Assert.Equal(detection?.Channel, result.Value.Instance.RequiredFramework);
        Assert.Equal(warning, result.Value.RuntimeWarning);
        Assert.Null(result.Message);
    }

    [Fact]
    public async Task ASaveOrADeletion_TellsEachStepAsItStarts()
    {
        SetupRunningProcess();
        var service = CreateService();
        List<string> steps = [];
        var progress = new Mock<IProgress<string>>();
        progress.Setup(p => p.Report(It.IsAny<string>())).Callback(steps.Add);
        _accounts.Setup(a => a.PrepareAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).Callback(() => steps.Add("account")).ReturnsAsync(ApiResult.CreateSuccess());
        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).Callback(() => steps.Add("rule")).ReturnsAsync(true);
        var site = CreateRunnableConfiguration();

        var added = await service.AddWebsiteAsync(site, _reverseProxyManager.Object, _accounts.Object, progress.Object);

        string preparing = _localizer[LK.Loading.PreparingAccount], saving = _localizer[LK.Loading.SavingRule], starting = _localizer[LK.Loading.StartingWebsite, site.Name];
        Assert.Equal([preparing, "account", saving, "rule", starting], steps);
        steps.Clear();
        var moved = CreateRunnableConfiguration();
        moved.Id = added.Value!.Instance.Id;

        Assert.True((await service.UpdateWebsiteAsync(moved, _reverseProxyManager.Object, _accounts.Object, progress.Object)).Success);

        // Stopped before its folder changes, so nothing is left to stop the second time
        string stopping = _localizer[LK.Loading.StoppingWebsite, site.Name];
        Assert.Equal([stopping, preparing, saving, stopping, starting], steps);
        steps.Clear();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).Callback(() => steps.Add("rule")).Returns(Task.CompletedTask);
        _accounts.Setup(a => a.RemoveAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>())).Callback(() => steps.Add("account")).ReturnsAsync(true);

        Assert.True((await service.RemoveWebsiteAsync(moved.Id, _reverseProxyManager.Object, _accounts.Object, progress.Object)).Success);

        Assert.Equal([stopping, _localizer[LK.Loading.DeletingRule], "rule", _localizer[LK.Loading.DeletingAccount], "account"], steps);
    }

    [Fact]
    public async Task ASavedSiteThatDoesNotStart_SaysWhy()
    {
        // Seen on DSM 7.4: the dialog closed without a word on a site left stopped
        SetupRunningProcess();
        _keeper.Setup(k => k.Start(It.IsAny<SiteCommand>())).Throws(new IOException("not there"));
        var service = CreateService();

        var added = (await service.AddWebsiteAsync(CreateRunnableConfiguration(), _reverseProxyManager.Object, _accounts.Object)).Value!;

        Assert.Equal(_localizer[LK.Error.OperationFailed], added.StartFailure);
        var edited = CreateRunnableConfiguration(sameFolder: true);
        edited.Id = added.Instance.Id;
        Assert.Equal(_localizer[LK.Error.OperationFailed], (await service.UpdateWebsiteAsync(edited, _reverseProxyManager.Object, _accounts.Object)).Value!.StartFailure);

        SetupRunningProcess();
        Assert.Null((await service.UpdateWebsiteAsync(edited, _reverseProxyManager.Object, _accounts.Object)).Value!.StartFailure);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_ForgetsThePreviousFramework_WhenTheNewApplicationIsUndetectable()
    {
        // Kept, the previous channel made the dialog offer to install a framework the new application may not need
        SetupRunningProcess();
        var service = CreateService();
        var config = CreateRunnableConfiguration();
        _assemblyRuntimeDetector.Setup(d => d.Detect(config.ApplicationRealPath, It.IsAny<IReadOnlyDictionary<string, string>>())).Returns(new AssemblyRuntimeInfo("8.0", true));
        var added = await service.AddWebsiteAsync(config, _reverseProxyManager.Object, _accounts.Object);
        Assert.Equal("8.0", added.Value!.Instance.RequiredFramework);

        var edited = CreateRunnableConfiguration();
        edited.Id = added.Value.Instance.Id;
        edited.ApplicationRealPath = Path.Combine(_tempDir, "Other.dll");
        File.WriteAllText(edited.ApplicationRealPath, String.Empty);
        var result = await service.UpdateWebsiteAsync(edited, _reverseProxyManager.Object, _accounts.Object);

        Assert.True(result.Success, result.Message);
        Assert.Null(result.Value!.Instance.RequiredFramework);
        Assert.Equal(RuntimeWarning.DetectionFailed, result.Value!.RuntimeWarning);
    }

    #endregion
}
