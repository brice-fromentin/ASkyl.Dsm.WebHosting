using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Globalization.Validators;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using TcpListener = System.Net.Sockets.TcpListener;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

[Trait("Category", "FileSystem")]
public class WebSiteHostingServiceTests : IDisposable
{
    readonly Mock<ILogger<WebSiteHostingService>> _logger;
    readonly Mock<ILogger<WebSitesConfigurationService>> _configLogger;
    readonly Mock<ILoggerFactory> _loggerFactory;
    readonly Mock<IProcessRunner> _processRunner;
    readonly Mock<IServiceScopeFactory> _scopeFactory;
    readonly Mock<IServiceScope> _serviceScope;
    readonly Mock<IServiceProvider> _serviceProvider;
    readonly Mock<IAssemblyRuntimeDetector> _assemblyRuntimeDetector;
    readonly Mock<ILocalizer> _localizer;
    readonly Mock<IReverseProxyManagerService> _reverseProxyManager;
    readonly string _tempDir;

    public WebSiteHostingServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"asm_host_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _logger = new Mock<ILogger<WebSiteHostingService>>();
        _configLogger = new Mock<ILogger<WebSitesConfigurationService>>();
        _loggerFactory = new Mock<ILoggerFactory>();
        _processRunner = new Mock<IProcessRunner>();
        _scopeFactory = new Mock<IServiceScopeFactory>();
        _serviceScope = new Mock<IServiceScope>();
        _serviceProvider = new Mock<IServiceProvider>();
        _assemblyRuntimeDetector = new Mock<IAssemblyRuntimeDetector>();
        _localizer = new Mock<ILocalizer>();
        _reverseProxyManager = new Mock<IReverseProxyManagerService>();

        // CreateLogger<T>() wraps factory.CreateLogger(name); an unmocked factory produces a null-backed
        // logger whose first log call throws, so hand back a real no-op logger.
        _loggerFactory.Setup(f => f.CreateLogger(It.IsAny<string>())).Returns(Mock.Of<ILogger>());

        _localizer.Setup(l => l[LK.Error.OperationFailed]).Returns("Operation failed");
        _localizer.Setup(l => l[LK.Error.InstanceNotFound]).Returns("Instance not found");
        _localizer.Setup(l => l[LK.Error.SiteNotFound, It.IsAny<object>()]).Returns("Site not found");
        _localizer.Setup(l => l[LK.Validation.EnvVarKeyTooLong, It.IsAny<object>(), It.IsAny<object>()]).Returns("Environment variable key too long");
        _localizer.Setup(l => l[LK.Validation.EnvVarValueTooLong, It.IsAny<object>(), It.IsAny<object>()]).Returns("Environment variable value too long");
        _localizer.Setup(l => l[LK.Error.RuntimeNotInstalled, It.IsAny<object>()]).Returns("Runtime not installed");
        _localizer.Setup(l => l[LK.Error.NoFreeInternalPort]).Returns("No free port");
        _localizer.Setup(l => l[LK.Error.SitesNotLoaded]).Returns("Sites not loaded");
        _reverseProxyManager.Setup(r => r.GetBackendPortsOfOtherRulesAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<int>());

        _scopeFactory.Setup(f => f.CreateScope()).Returns(_serviceScope.Object);
        _serviceScope.As<IDisposable>().Setup(d => d.Dispose());
        _serviceProvider.Setup(p => p.GetService(It.IsAny<Type>()))
            .Returns((Type type) =>
            {
                if (type == typeof(IReverseProxyManagerService))
                {
                    return _reverseProxyManager.Object;
                }

                return null;
            });
        _serviceScope.Setup(s => s.ServiceProvider).Returns(_serviceProvider.Object);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    WebSiteHostingService CreateService(IServiceScopeFactory? scopeFactory = null, ILogger<WebSiteHostingService>? logger = null)
    {
        var configService = new WebSitesConfigurationService(_configLogger.Object, _tempDir);
        return new WebSiteHostingService(
            logger ?? _logger.Object,
            _loggerFactory.Object,
            _processRunner.Object,
            configService,
            scopeFactory ?? _scopeFactory.Object,
            _assemblyRuntimeDetector.Object,
            new WebSiteConfigurationValidator(),
            _localizer.Object);
    }

    /// <summary>
    /// Configuration pointing at a real file so the lifecycle manager's existence check passes.
    /// </summary>
    WebSiteConfiguration CreateRunnableConfiguration()
    {
        return new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = _tempDir,
            ApplicationRealPath = Path.Combine(_tempDir, "MyApp.dll"),
            HostName = "test.local"
        };
    }

    /// <summary>
    /// Makes the runner hand back a live handle and stubs the update side effects. The handle reports itself exited once
    /// signalled, as a real process does: one stuck running would hide restart bugs.
    /// </summary>
    Mock<IProcessHandle> SetupRunningProcess()
    {
        File.WriteAllText(Path.Combine(_tempDir, "MyApp.dll"), String.Empty);

        var exited = false;
        var handle = new Mock<IProcessHandle>();

        handle.SetupGet(h => h.Id).Returns(4242);
        handle.SetupGet(h => h.HasExited).Returns(() => exited);
        handle.Setup(h => h.SendGracefulShutdownSignal()).Callback(() => exited = true);
        handle.Setup(h => h.Kill()).Callback(() => exited = true);

        _processRunner.Setup(r => r.Start(It.IsAny<ProcessStartInfo>())).Returns(handle.Object);

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _reverseProxyManager.Setup(r => r.UpdateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _assemblyRuntimeDetector.Setup(d => d.Detect(It.IsAny<string>())).Returns((AssemblyRuntimeInfo?)null);

        return handle;
    }

    /// <summary>
    /// Adds a site and returns its id; AddWebsiteAsync starts it, IsEnabled and AutoStart both defaulting to true.
    /// </summary>
    async Task<Guid> AddRunningSiteAsync(WebSiteHostingService service)
    {
        var added = await service.AddWebsiteAsync(CreateRunnableConfiguration());

        Assert.True(added.Success);
        Assert.NotNull(added.Value);
        Assert.True(added.Value.Instance.IsRunning);

        return added.Value.Instance.Id;
    }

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
        var result = await service.StartWebsiteAsync(nonExistentId);

        // Assert
        Assert.False(result.Success);
        Assert.NotEqual(ApiErrorCode.None, result.ErrorCode);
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
        var result = await service.RemoveWebsiteAsync(nonExistentId);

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
        var result = await service.UpdateWebsiteAsync(config);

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
        var renamed = CreateRunnableConfiguration();
        renamed.Id = id;
        renamed.Name = "RenamedSite";

        var result = await service.UpdateWebsiteAsync(renamed);

        // Assert
        Assert.True(result.Success);
        _processRunner.Verify(r => r.Start(It.IsAny<ProcessStartInfo>()), Times.Once);
        handle.Verify(h => h.Kill(), Times.Never);
        handle.Verify(h => h.SendGracefulShutdownSignal(), Times.Never);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_WhenChangeRequiresNoRestart_ReachesTheRunningSitesManager()
    {
        // The running site's manager must take a new name and shutdown timeout, not keep those it was created with
        SetupRunningProcess();
        _localizer.Setup(l => l[LK.Error.SiteAlreadyRunning, It.IsAny<object>()]).Returns<string, object[]>((_, arguments) => $"{arguments[0]} is running");

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var renamed = CreateRunnableConfiguration();
        renamed.Id = id;
        renamed.Name = "RenamedSite";

        await service.UpdateWebsiteAsync(renamed);
        var result = await service.StartWebsiteAsync(id);

        Assert.Equal("RenamedSite is running", result.Message);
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
        var disabled = CreateRunnableConfiguration();
        disabled.Id = id;
        disabled.Name = "RenamedSite";
        disabled.ProcessTimeoutSeconds = 45;
        disabled.IsEnabled = false;

        await service.UpdateWebsiteAsync(disabled);

        Assert.Contains("Site 'RenamedSite' sent SIGTERM (timeout 45s)", recorder.Messages);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_KeepsTheAssignedPort_WhateverTheClientSends()
    {
        // The port is the server's: an edit carrying another one must neither move the site nor restart it
        var handle = SetupRunningProcess();
        var service = CreateService();
        var id = await AddRunningSiteAsync(service);
        var assigned = (await service.GetAllWebsitesAsync()).Value!.Single().Configuration.InternalPort;

        var edited = CreateRunnableConfiguration();
        edited.Id = id;
        edited.InternalPort = assigned + 1;

        var result = await service.UpdateWebsiteAsync(edited);

        Assert.True(result.Success);
        Assert.Equal(assigned, result.Value!.Instance.Configuration.InternalPort);
        _processRunner.Verify(r => r.Start(It.IsAny<ProcessStartInfo>()), Times.Once);
        handle.Verify(h => h.SendGracefulShutdownSignal(), Times.Never);
    }

    #endregion

    #region Scope Disposal

    [Fact]
    public async Task AddWebsiteAsync_DisposesItsScopes_WithoutTrippingTheRealContainer()
    {
        // IDsmSession is IAsyncDisposable only: a real container refuses a synchronous Dispose on a scope holding it,
        // which the mocked scope factory of the other tests cannot see.
        SetupRunningProcess();

        var services = new ServiceCollection();

        services.AddScoped<IReverseProxyManagerService, AsyncOnlyReverseProxyManagerService>();

        await using var provider = services.BuildServiceProvider();

        var service = CreateService(provider.GetRequiredService<IServiceScopeFactory>());

        // Act
        var result = await service.AddWebsiteAsync(CreateRunnableConfiguration());

        // Assert
        Assert.True(result.Success);
    }

    /// <summary>
    /// Mirrors DsmSession: disposable only asynchronously, so a scope holding it cannot be disposed synchronously.
    /// </summary>
    sealed class AsyncOnlyReverseProxyManagerService : IReverseProxyManagerService, IAsyncDisposable
    {
        public Task<bool> CreateAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task UpdateAsync(WebSiteConfiguration previous, WebSiteConfiguration site, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlySet<int>> GetBackendPortsOfOtherRulesAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
        var result = await service.RemoveWebsiteAsync(id);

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
        _localizer.Setup(l => l[LK.Home.ReverseProxyRuleLeft, It.IsAny<object>()])
            .Returns((string _, object[] arguments) => $"rule left: {arguments[0]}");

        var service = CreateService();
        var id = await AddRunningSiteAsync(service);

        // Act
        var result = await service.RemoveWebsiteAsync(id);

        // Assert
        Assert.True(result.Success, result.Message);
        Assert.Equal("rule left: https://test.local:443", result.Message);
        Assert.Empty((await service.GetAllWebsitesAsync()).Value!);
    }

    [Fact]
    public async Task RemoveWebsiteAsync_WhenDsmDeletesTheRule_SaysNothingMore()
    {
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = CreateService();
        var result = await service.RemoveWebsiteAsync(await AddRunningSiteAsync(service));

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
        var result = await service.RemoveWebsiteAsync(id);

        // Assert
        Assert.False(result.Success);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenPersistenceFails_DeletesTheReverseProxyRuleItCreated()
    {
        // Arrange — AddSiteAsync rejects a duplicate name after the rule exists in DSM, where a leftover is invisible from here.
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.DeleteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var duplicate = CreateRunnableConfiguration();
        duplicate.HostName = "other.local";

        // Act
        var result = await service.AddWebsiteAsync(duplicate);

        // Assert
        Assert.False(result.Success);
        _reverseProxyManager.Verify(r => r.CreateAsync(duplicate, It.IsAny<CancellationToken>()), Times.Once);
        _reverseProxyManager.Verify(r => r.DeleteAsync(duplicate, It.IsAny<CancellationToken>()), Times.Once);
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

        // A directory where the atomic save wants to put its temporary file: the write fails
        Directory.CreateDirectory(Path.Combine(_tempDir, WebSitesConfigurationService.ConfigurationFileName + WebSitesConfigurationService.ConfigurationTempExtension));

        var result = await service.AddWebsiteAsync(configuration);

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
            () => service.AddWebsiteAsync(configuration, cancellation.Token));

        _reverseProxyManager.Verify(r => r.DeleteAsync(configuration, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AddWebsiteAsync_WhenAnotherSiteHasTheSameRule_IsRefusedBeforeAskingForAccess()
    {
        // DSM's rule is found by host name, ports and protocol: a second site with the same four would share it. Refused
        // first, so the user is not asked to open a folder for a site that is refused anyway
        SetupRunningProcess();
        _localizer.Setup(l => l[LK.Error.ReverseProxyRuleShared, It.IsAny<object>()]).Returns<string, object[]>((_, arguments) => $"Rule shared with {arguments[0]}");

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
            var result = await service.AddWebsiteAsync(twin);

            Assert.False(result.Success);
            Assert.Equal("Rule shared with TestSite", result.Message);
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
        _localizer.Setup(l => l[LK.Error.ReverseProxyRuleShared, It.IsAny<object>()]).Returns<string, object[]>((_, arguments) => $"Rule shared with {arguments[0]}");

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var second = CreateRunnableConfiguration();
        second.Name = "SecondSite";
        second.HostName = "second.local";

        var added = await service.AddWebsiteAsync(second);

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
            var result = await service.UpdateWebsiteAsync(moved);

            Assert.False(result.Success);
            Assert.Equal("Rule shared with TestSite", result.Message);
            // What the dialog shows under the host name rather than in a message box
            Assert.Equal(ApiErrorCode.AddressInUse, result.ErrorCode);
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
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

        var added = await service.AddWebsiteAsync(second);

        var moved = CreateRunnableConfiguration();
        moved.Id = added.Value!.Instance.Id;
        moved.Name = second.Name;
        moved.PublicPort = publicPort;
        moved.HostName = hostName;
        moved.Protocol = protocol;

        var result = await service.UpdateWebsiteAsync(moved);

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

        var results = await Task.WhenAll(service.AddWebsiteAsync(CreateRunnableConfiguration()), service.AddWebsiteAsync(twin));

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

        var result = await service.AddWebsiteAsync(twin);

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

        await Task.WhenAll(service.UpdateWebsiteAsync(moved), service.RemoveWebsiteAsync(id));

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
        var added = await service.AddWebsiteAsync(other);

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(200);

                return true;
            });

        var moved = CreateRunnableConfiguration();
        moved.Id = added.Value!.Instance.Id;
        moved.Name = other.Name;

        var results = await Task.WhenAll(service.AddWebsiteAsync(CreateRunnableConfiguration()), service.UpdateWebsiteAsync(moved));

        Assert.Single(results, result => result.Success);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_WhenPersistenceFails_RestoresThePreviousReverseProxyRule()
    {
        // Arrange — two sites, then rename the second onto the first's name. UpdateSiteAsync rejects
        // that, but DSM has already been pointed at the new configuration.
        SetupRunningProcess();

        var service = CreateService();

        await AddRunningSiteAsync(service);

        var second = CreateRunnableConfiguration();
        second.Name = "SecondSite";
        second.HostName = "second.local";

        var added = await service.AddWebsiteAsync(second);

        Assert.True(added.Success);

        var renamed = CreateRunnableConfiguration();
        renamed.Id = added.Value!.Instance.Id;
        renamed.HostName = "second.local";

        _reverseProxyManager.Invocations.Clear();

        // Act
        var result = await service.UpdateWebsiteAsync(renamed);

        // Assert
        Assert.False(result.Success);
        _reverseProxyManager.Verify(r => r.UpdateAsync(second, renamed, It.IsAny<CancellationToken>()), Times.Once);

        // DSM must end up describing what is on disk, which is still the site under its own name.
        _reverseProxyManager.Verify(
            r => r.UpdateAsync(renamed, It.Is<WebSiteConfiguration>(c => c.Name == "SecondSite"), It.IsAny<CancellationToken>()),
            Times.Once);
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

        var firstPort = (await service.AddWebsiteAsync(first)).Value!.Instance.Configuration.InternalPort;
        var secondPort = (await service.AddWebsiteAsync(second)).Value!.Instance.Configuration.InternalPort;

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

        var added = await service.AddWebsiteAsync(CreateRunnableConfiguration());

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

        var added = await CreateService().AddWebsiteAsync(CreateRunnableConfiguration());

        Assert.True(added.Success, added.Message);
        Assert.DoesNotContain(added.Value!.Instance.Configuration.InternalPort, forwarded);
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenTheConfigurationCannotBeRead_TouchesNoRule()
    {
        // Unreadable, it hides its sites: a rule at the new site's address may be one of theirs, and must stay as it is
        SetupRunningProcess();
        await File.WriteAllTextAsync(Path.Combine(_tempDir, WebSitesConfigurationService.ConfigurationFileName), "{ not json");

        var result = await CreateService().AddWebsiteAsync(CreateRunnableConfiguration());

        Assert.Equal("Sites not loaded", result.Message);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
        _reverseProxyManager.Verify(r => r.UpdateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartAsync_ASiteAutostartCannotStart_IsLoggedByName_NeverByItsLocalizedMessage()
    {
        // The browser's language, or the system's, would otherwise decide the language of the log
        const string localized = "«texte localisé»";
        _localizer.Setup(l => l[LK.Error.ApplicationBinaryNotFound, It.IsAny<object>()]).Returns(localized);
        var site = CreateRunnableConfiguration();
        site.ApplicationRealPath = Path.Combine(_tempDir, "Missing.dll");
        await new WebSitesConfigurationService(_configLogger.Object, _tempDir).AddSiteAsync(site);
        var logger = new CapturingLogger<WebSiteHostingService>();

        var service = CreateService(logger: logger);
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(site.Name, StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message => message.Contains(localized, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AddWebsiteAsync_WhenTheRuleCannotBeCreated_LogsNoLocalizedMessage()
    {
        const string localized = "«texte localisé»";
        _localizer.Setup(l => l[LK.Error.OperationFailed]).Returns(localized);
        _localizer.Setup(l => l[LK.Error.FailedToCreateReverseProxy, It.IsAny<object>()]).Returns(localized);
        SetupRunningProcess();
        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DSM refused"));
        var logger = new CapturingLogger<WebSiteHostingService>();

        var result = await CreateService(logger: logger).AddWebsiteAsync(CreateRunnableConfiguration());

        Assert.False(result.Success);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error);
        Assert.DoesNotContain(logger.Messages, message => message.Contains(localized, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AddWebsiteAsync_AfterAStartThatLoadedEverySite_IsAccepted()
    {
        // The guard runs in front of every add: a startup that left a saved site out would refuse them all
        SetupRunningProcess();
        await new WebSitesConfigurationService(_configLogger.Object, _tempDir).AddSiteAsync(CreateRunnableConfiguration());

        var service = CreateService();
        await service.StartAsync(CancellationToken.None);

        try
        {
            var second = CreateRunnableConfiguration();
            second.Name = "SecondSite";
            second.HostName = "second.local";

            var added = await service.AddWebsiteAsync(second);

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
        await new WebSitesConfigurationService(_configLogger.Object, _tempDir).AddSiteAsync(saved);

        var unreadable = Path.Combine(_tempDir, "Unreadable.dll");
        await File.WriteAllTextAsync(unreadable, String.Empty);
        File.SetUnixFileMode(unreadable, UnixFileMode.None);

        // Root reads it anyway: the readability check would pass and this test would prove nothing
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(unreadable));

        var newcomer = CreateRunnableConfiguration();
        newcomer.Name = "Newcomer";
        newcomer.ApplicationRealPath = unreadable;

        var result = await CreateService().AddWebsiteAsync(newcomer);

        Assert.Equal("Sites not loaded", result.Message);
        Assert.NotEqual(ApiErrorCode.ApplicationNotReadable, result.ErrorCode);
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
            result = await service.AddWebsiteAsync(site);

            if (result.Success)
            {
                var port = result.Value!.Instance.Configuration.InternalPort;
                Assert.InRange(port, WebSiteHostingService.FirstSitePort, WebSiteConstants.ReservedPortLast);
                Assert.True(ports.Add(port), $"port {port} assigned twice");
            }
        }
        while (result.Success);

        Assert.Equal("No free port", result.Message);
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
        var result = await service.AddWebsiteAsync(config);

        // Assert — compared against the validator's own output rather than a literal, so the
        // assertion holds under any culture and proves the message came from the validator.
        var expected = new WebSiteConfigurationValidator().Validate(config).ToMessage();

        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // The package runs on Linux only; Windows has no Unix file mode to close the folder with
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task AddWebsiteAsync_RefusesAnApplicationThisProcessCannotRead_WithoutSideEffects()
    {
        // Arrange — a folder this process may not enter, as a shared folder closed to DSM's http group is to the package
        var service = CreateService();
        var config = CreateRunnableConfiguration();
        var closed = Path.Combine(_tempDir, "closed");
        Directory.CreateDirectory(closed);
        config.ApplicationRealPath = Path.Combine(closed, "MyApp.dll");
        File.WriteAllText(config.ApplicationRealPath, String.Empty);
        File.SetUnixFileMode(closed, UnixFileMode.None);
        _localizer.Setup(l => l[LK.Error.ApplicationNotReadable, It.IsAny<object>()]).Returns("Application not readable");

        try
        {
            // The precondition the scenario needs: under root, the mode would not close the folder
            Assert.Throws<UnauthorizedAccessException>(() => File.OpenRead(config.ApplicationRealPath).Dispose());

            // Act
            var result = await service.AddWebsiteAsync(config);

            // Assert — refused before the reverse-proxy rule, so nothing is left behind, and marked so the dialog can
            // offer to grant the access
            Assert.False(result.Success);
            Assert.Equal("Application not readable", result.Message);
            Assert.Equal(ApiErrorCode.ApplicationNotReadable, result.ErrorCode);
            _reverseProxyManager.Verify(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        finally
        {
            // Reopened so Dispose can delete the temporary directory
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task AddWebsiteAsync_ReturnsFailure_WhenEnvVarKeyTooLong()
    {
        // Arrange
        var service = CreateService();
        var longKey = new string('A', 300);
        var config = new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = "/volume1/web",
            ApplicationRealPath = "/volume1/web/app.dll",
            HostName = "test.local",
            AdditionalEnvironmentVariables = new Dictionary<string, string> { [longKey] = "value" }
        };

        // Act
        var result = await service.AddWebsiteAsync(config);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("Environment variable key too long", result.Message);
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
        var result = await service.AddWebsiteAsync(config);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("Environment variable value too long", result.Message);
    }

    [Fact]
    public async Task AddWebsiteAsync_ReturnsFailure_WhenEnvVarKeyIsEmpty()
    {
        // Arrange
        var service = CreateService();
        var config = new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = "/volume1/web",
            ApplicationRealPath = "/volume1/web/app.dll",
            HostName = "test.local",
            AdditionalEnvironmentVariables = new Dictionary<string, string> { [""] = "value" }
        };

        // Act
        var result = await service.AddWebsiteAsync(config);

        // Assert
        Assert.False(result.Success);
        Assert.Contains("Environment variable key too long", result.Message);
    }

    [Fact]
    public async Task AddWebsiteAsync_Succeeds_WithValidConfiguration()
    {
        // Arrange
        var service = CreateService();
        var config = new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = "/volume1/web/app",
            ApplicationRealPath = "/volume1/web/app/MyApp.dll",
            HostName = "test.local"
        };

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _assemblyRuntimeDetector.Setup(d => d.Detect(config.ApplicationRealPath))
            .Returns((AssemblyRuntimeInfo?)null);

        // Act
        var result = await service.AddWebsiteAsync(config);

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Equal("TestSite", result.Value!.Instance.Configuration.Name);
    }

    [Fact]
    public async Task AddWebsiteAsync_Succeeds_WithRuntimeDetection()
    {
        // Arrange
        var service = CreateService();
        var config = new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = "/volume1/web/app",
            ApplicationRealPath = "/volume1/web/app/MyApp.dll",
            HostName = "test.local"
        };

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _assemblyRuntimeDetector.Setup(d => d.Detect(config.ApplicationRealPath))
            .Returns(new AssemblyRuntimeInfo("8.0", true));

        // Act
        var result = await service.AddWebsiteAsync(config);

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Equal("8.0", result.Value!.Instance.RequiredFramework);
        Assert.Equal(RuntimeWarning.None, result.Value!.RuntimeWarning);
    }

    [Fact]
    public async Task UpdateWebsiteAsync_ForgetsThePreviousFramework_WhenTheNewApplicationIsUndetectable()
    {
        // Kept, the previous channel made the dialog offer to install a framework the new application may not need
        SetupRunningProcess();
        var service = CreateService();
        var config = CreateRunnableConfiguration();
        _assemblyRuntimeDetector.Setup(d => d.Detect(config.ApplicationRealPath)).Returns(new AssemblyRuntimeInfo("8.0", true));
        var added = await service.AddWebsiteAsync(config);
        Assert.Equal("8.0", added.Value!.Instance.RequiredFramework);

        var edited = CreateRunnableConfiguration();
        edited.Id = added.Value.Instance.Id;
        edited.ApplicationRealPath = Path.Combine(_tempDir, "Other.dll");
        File.WriteAllText(edited.ApplicationRealPath, String.Empty);
        var result = await service.UpdateWebsiteAsync(edited);

        Assert.True(result.Success, result.Message);
        Assert.Null(result.Value!.Instance.RequiredFramework);
        Assert.Equal(RuntimeWarning.DetectionFailed, result.Value!.RuntimeWarning);
    }

    [Fact]
    public async Task AddWebsiteAsync_ReturnsWarning_WhenRuntimeNotInstalled()
    {
        // Arrange
        var service = CreateService();
        var config = new WebSiteConfiguration
        {
            Name = "TestSite",
            ApplicationPath = "/volume1/web/app",
            ApplicationRealPath = "/volume1/web/app/MyApp.dll",
            HostName = "test.local"
        };

        _reverseProxyManager.Setup(r => r.CreateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _assemblyRuntimeDetector.Setup(d => d.Detect(config.ApplicationRealPath))
            .Returns(new AssemblyRuntimeInfo("9.0", false));

        // Act
        var result = await service.AddWebsiteAsync(config);

        // Assert: a success, since the site is saved, with the warning the dialog acts on
        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Equal(RuntimeWarning.FrameworkMissing, result.Value!.RuntimeWarning);
        Assert.Null(result.Message);
    }

    #endregion
}
