using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.ReverseProxy;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Components.Dialogs;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Verifies ReverseProxyManagerService drives DSM's reverse proxy rules through IDsmSession.
/// </summary>
public class ReverseProxyManagerServiceTests
{
    readonly Mock<IDsmSession> _dsmSession;
    readonly Mock<ILogger<ReverseProxyManagerService>> _logger;

    public ReverseProxyManagerServiceTests()
    {
        _dsmSession = new Mock<IDsmSession>();
        _logger = new Mock<ILogger<ReverseProxyManagerService>>();
    }

    ReverseProxyManagerService CreateService()
    {
        return new ReverseProxyManagerService(_logger.Object, _dsmSession.Object);
    }

    WebSiteConfiguration CreateSite(string name = "TestSite")
    {
        return new WebSiteConfiguration
        {
            Id = Guid.NewGuid(),
            Name = name,
            ApplicationPath = "/volume1/web/test",
            ApplicationRealPath = "/volume1/web/test/app.dll",
            InternalPort = 5001,
            PublicPort = 443,
            HostName = "test.local",
            Protocol = ProtocolType.HTTPS,
            EnableHSTS = false
        };
    }

    const string AccessControlProfile = "an-access-control-profile";

    // DSM's answer to a non-administrator calling an administrator-only API
    const int PermissionDeniedCode = 105;

    ReverseProxy CreateProxy(Guid? uuid = null)
    {
        return new ReverseProxy
        {
            UUID = uuid ?? Guid.NewGuid(),
            Description = $"{ReverseProxyManagerService.DescriptionPrefix}TestSite",
            Frontend = new ReverseProxyFrontend("test.local", 443, (int)ProtocolType.HTTPS, new ReverseProxyHttps(false)) { Acl = AccessControlProfile },
            Backend = new ReverseProxyBackend(ReverseProxyManagerService.Localhost, 5001, (int)ProtocolType.HTTP)
        };
    }

    #region CreateAsync

    [Fact]
    public async Task CreateAsync_NewProxy_CreatesSuccessfully()
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();
        var createdProxy = CreateProxy(uuid: Guid.NewGuid());
        var listCallCount = 0;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(() =>
            {
                var count = Interlocked.Increment(ref listCallCount);

                if (count == 1)
                {
                    return new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [] } };
                }

                return new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [createdProxy] } };
            });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyCreateParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        // Act
        var created = await service.CreateAsync(site);

        // Assert
        Assert.True(created);
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Exactly(2));

        _dsmSession.Verify(
            s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyCreateParameters>()),
            Times.Once);
    }

    [Fact]
    public async Task CreateAsync_AlreadyExists_TakesTheRuleOverInsteadOfCreatingOne()
    {
        // Same port as the leftover's, the usual case once sites are recreated in their old order: it still carries the
        // old site's name and HSTS
        var service = CreateService();
        var site = CreateSite("Recreated");
        site.EnableHSTS = true;
        var existingProxy = CreateProxy(uuid: Guid.NewGuid());
        ReverseProxyUpdateParameters? sent = null;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [existingProxy] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()))
            .Callback<IApiParameters, CancellationToken>((parameters, _) => sent = (ReverseProxyUpdateParameters)parameters)
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        var created = await service.CreateAsync(site);

        // No create call, and the caller is told the rule was not its own
        Assert.False(created);
        _dsmSession.Verify(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyCreateParameters>()), Times.Never);
        Assert.NotNull(sent);
        Assert.Equal(existingProxy.UUID, sent.Parameters.UUID);
        Assert.Equal($"{ReverseProxyManagerService.DescriptionPrefix}Recreated", sent.Parameters.Description);
        Assert.True(sent.Parameters.Frontend.Https!.Hsts);
    }

    [Fact]
    public async Task GetBackendPortsOfOtherRulesAsync_ListsEveryRuleAtAnotherAddress()
    {
        // The site's own address is left out, its package rule being taken over; a rule made in DSM by hand counts
        var site = CreateSite();
        var atTheSitesAddress = CreateProxy() with { Backend = new ReverseProxyBackend(ReverseProxyManagerService.Localhost, 64001, (int)ProtocolType.HTTP) };
        var elsewhere = CreateProxy() with
        {
            Frontend = new ReverseProxyFrontend("other.local", 443, (int)ProtocolType.HTTPS, new ReverseProxyHttps(false)),
            Backend = new ReverseProxyBackend(ReverseProxyManagerService.Localhost, 64002, (int)ProtocolType.HTTP)
        };
        var foreign = elsewhere with { Description = "made in DSM", Backend = new ReverseProxyBackend(ReverseProxyManagerService.Localhost, 64003, (int)ProtocolType.HTTP) };

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [atTheSitesAddress, elsewhere, foreign] } });

        var ports = await CreateService().GetBackendPortsOfOtherRulesAsync(site);

        Assert.Equal(new HashSet<int> { 64002, 64003 }, ports);
    }

    [Fact]
    public async Task GetBackendPortsOfOtherRulesAsync_WhenDsmRefusesTheList_Throws()
    {
        // Empty, the set would hand the site a port a rule still forwards to
        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = false });

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService().GetBackendPortsOfOtherRulesAsync(CreateSite()));
    }

    [Fact]
    public async Task CreateAsync_ReusesARuleAnUninstallLeftAtItsAddress_PointingItAtTheAssignedPort()
    {
        // The leftover forwards to the port its site had; DSM refuses a second rule there (4154) whatever its port
        var service = CreateService();
        var site = CreateSite();
        site.InternalPort = WebSiteHostingService.FirstSitePort;
        var leftover = CreateProxy();
        ReverseProxyUpdateParameters? sent = null;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [leftover] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()))
            .Callback<IApiParameters, CancellationToken>((parameters, _) => sent = (ReverseProxyUpdateParameters)parameters)
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        var created = await service.CreateAsync(site);

        // Not this call's own: a failed save must not delete it
        Assert.False(created);
        _dsmSession.Verify(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyCreateParameters>()), Times.Never);
        Assert.NotNull(sent);
        Assert.Equal(leftover.UUID, sent.Parameters.UUID);
        Assert.Equal(site.InternalPort, sent.Parameters.Backend.Port);
    }

    [Theory]
    [InlineData(ProtocolType.HTTP, WebSiteConfigurationDialog.DefaultHttpPublicPort, false)]
    [InlineData(ProtocolType.HTTPS, WebSiteConstants.DefaultPublicPort, true)]
    public async Task CreateAsync_SendsHsts_OnlyOverHttps(ProtocolType protocol, int publicPort, bool expected)
    {
        // The dialog greys HSTS out over HTTP, where a browser ignores it anyway: nothing asks DSM for it there
        var site = CreateSite();
        site.Protocol = protocol;
        site.PublicPort = publicPort;
        site.EnableHSTS = true;
        var readBack = CreateProxy() with { Frontend = new ReverseProxyFrontend("test.local", publicPort, (int)protocol, new ReverseProxyHttps(expected)) };
        ReverseProxyCreateParameters? sent = null;
        var lists = 0;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(() =>
            {
                List<ReverseProxy> entries = Interlocked.Increment(ref lists) == 1 ? [] : [readBack];

                return new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = entries } };
            });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyCreateParameters>()))
            .Callback<IApiParameters, CancellationToken>((parameters, _) => sent = (ReverseProxyCreateParameters)parameters)
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        Assert.True(await CreateService().CreateAsync(site));
        Assert.Equal(expected, sent!.Parameters.Frontend.Https.Hsts);
        // DSM's own WebSocket pair, as its rule editor adds it: without it a site's WebSocket never gets through
        Assert.Equal([("Upgrade", "$http_upgrade"), ("Connection", "$connection_upgrade")], sent.Parameters.CustomizeHeaders.Select(h => (h.Name, h.Value)));
    }

    [Fact]
    public async Task UpdateAsync_AddsTheWebSocketPairAnOlderRuleLacks_KeepingTheHeadersSetInDsm()
    {
        // Rules created before 0.8.6 had none: an edit completes them, leaving a header the administrator added alone
        var custom = new ReverseProxyCustomHeader { Name = "X-Custom", Value = "kept" };
        var upgrade = new ReverseProxyCustomHeader { Name = "upgrade", Value = "$http_upgrade" };
        ReverseProxyUpdateParameters? sent = null;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [CreateProxy() with { CustomizeHeaders = [custom, upgrade] }] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()))
            .Callback<IApiParameters, CancellationToken>((parameters, _) => sent = (ReverseProxyUpdateParameters)parameters)
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        await CreateService().UpdateAsync(CreateSite(), CreateSite());

        Assert.Equal(["X-Custom", "upgrade", "Connection"], sent!.Parameters.CustomizeHeaders.Select(h => h.Name));
        Assert.Equal("$connection_upgrade", sent.Parameters.CustomizeHeaders[2].Value);
    }

    [Fact]
    public async Task UpdateAsync_ARuleDsmListsWithNullHeaders_GetsThePair()
    {
        // The serializer leaves an explicit null in place of the empty list: copied before, read since the pair
        ReverseProxyUpdateParameters? sent = null;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [CreateProxy() with { CustomizeHeaders = null! }] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()))
            .Callback<IApiParameters, CancellationToken>((parameters, _) => sent = (ReverseProxyUpdateParameters)parameters)
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        await CreateService().UpdateAsync(CreateSite(), CreateSite());

        Assert.Equal(["Upgrade", "Connection"], sent!.Parameters.CustomizeHeaders.Select(h => h.Name));
    }

    [Fact]
    public async Task UpdateAsync_OverHttp_SendsNoHsts()
    {
        var site = CreateSite();
        site.Protocol = ProtocolType.HTTP;
        site.PublicPort = WebSiteConfigurationDialog.DefaultHttpPublicPort;
        site.EnableHSTS = true;
        ReverseProxyUpdateParameters? sent = null;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [CreateProxy()] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()))
            .Callback<IApiParameters, CancellationToken>((parameters, _) => sent = (ReverseProxyUpdateParameters)parameters)
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        await CreateService().UpdateAsync(CreateSite(), site);

        Assert.False(sent!.Parameters.Frontend.Https!.Hsts);
    }

    [Fact]
    public async Task CreateAsync_ThrowsOnApiFailure()
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();
        var listCallCount = 0;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(() =>
            {
                var count = Interlocked.Increment(ref listCallCount);

                if (count == 1)
                {
                    return new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [] } };
                }

                return new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [] } };
            });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyCreateParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = false, Error = new ApiError { Code = -1 } });

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(site));

        // Assert - List was called once (before create attempt; create fails so verification List is not reached)
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);
    }

    [Fact]
    public async Task CreateAsync_WhenARuleThePackageDidNotCreateHasTheAddress_LeavesItAlone()
    {
        // Only a rule described with the package's prefix is the package's: one made by hand is never taken over
        var handMade = CreateProxy() with { Description = "Made in DSM" };
        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [handMade] } });
        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyCreateParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = false, Error = new ApiError { Code = 4154 } });

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService().CreateAsync(CreateSite()));

        _dsmSession.Verify(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyCreateParameters>()), Times.Once);
    }

    #endregion

    #region UpdateAsync

    [Fact]
    public async Task UpdateAsync_ExistingProxy_UpdatesSuccessfully()
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();
        var existingProxy = CreateProxy(uuid: Guid.NewGuid());

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [existingProxy] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        // Act
        await service.UpdateAsync(site, site);

        // Assert
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);

        _dsmSession.Verify(
            s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()),
            Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_NotFound_ThrowsException()
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [] } });

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(site, site));
        Assert.Contains("not found", exception.Message, StringComparison.Ordinal);

        // Assert - no update call should be made
        _dsmSession.Verify(
            s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()),
            Times.Never);
    }

    [Theory]
    [InlineData(5002, 443, "test.local", ProtocolType.HTTPS)]
    [InlineData(5001, 8443, "test.local", ProtocolType.HTTPS)]
    [InlineData(5001, 443, "renamed.local", ProtocolType.HTTPS)]
    [InlineData(5001, 443, "test.local", ProtocolType.HTTP)]
    public async Task UpdateAsync_WhenAKeyFieldChanges_UpdatesTheRuleOfThePreviousConfiguration(int internalPort, int publicPort, string hostName, ProtocolType protocol)
    {
        // DSM still holds the old values: looking the rule up by the new ones never found it
        var existingProxy = CreateProxy();
        var site = CreateSite();
        site.InternalPort = internalPort;
        site.PublicPort = publicPort;
        site.HostName = hostName;
        site.Protocol = protocol;

        await AssertUpdatesAsync(existingProxy, CreateSite(), site);
    }

    [Fact]
    public async Task UpdateAsync_WhenRulesHoldBothConfigurations_UpdatesThePreviousOne()
    {
        // Another of the package's rules can hold the new values: it is not this site's
        var site = CreateSite();
        site.HostName = "renamed.local";
        var foreignProxy = CreateProxy() with { Frontend = new ReverseProxyFrontend("renamed.local", 443, (int)ProtocolType.HTTPS, new ReverseProxyHttps(false)) };

        await AssertUpdatesAsync(CreateProxy(), CreateSite(), site, foreignProxy);
    }

    [Fact]
    public async Task UpdateAsync_WhenTheRuleAlreadyHoldsTheNewConfiguration_UpdatesIt()
    {
        // DSM can be ahead of the disk: an update whose answer was lost, or a rule edited in DSM by hand
        var previous = CreateSite();
        previous.HostName = "previous.local";

        await AssertUpdatesAsync(CreateProxy(), previous, CreateSite());
    }

    async Task AssertUpdatesAsync(ReverseProxy existingProxy, WebSiteConfiguration previous, WebSiteConfiguration site, params ReverseProxy[] foreignProxies)
    {
        ReverseProxyUpdateParameters? sent = null;

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [.. foreignProxies, existingProxy] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()))
            .Callback<IApiParameters, CancellationToken>((parameters, _) => sent = (ReverseProxyUpdateParameters)parameters)
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        await CreateService().UpdateAsync(previous, site);

        _dsmSession.Verify(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()), Times.Once);
        Assert.NotNull(sent);
        Assert.Equal(existingProxy.UUID, sent.Parameters.UUID);
        Assert.Equal(site.HostName, sent.Parameters.Frontend.Fqdn);
        Assert.Equal(site.PublicPort, sent.Parameters.Frontend.Port);
        Assert.Equal((int)site.Protocol, sent.Parameters.Frontend.Protocol);
        Assert.Equal(site.InternalPort, sent.Parameters.Backend.Port);

        // Rebuilt rather than copied, the frontend lost the access control profile set on the rule in DSM (measured)
        Assert.Equal(AccessControlProfile, sent.Parameters.Frontend.Acl);
    }

    [Fact]
    public async Task UpdateAsync_DoesNotFallBackOnARuleThePackageDidNotCreate()
    {
        var site = CreateSite();
        site.HostName = "renamed.local";
        var handMade = CreateProxy() with
        {
            Description = "Made in DSM",
            Frontend = new ReverseProxyFrontend("renamed.local", 443, (int)ProtocolType.HTTPS, new ReverseProxyHttps(false))
        };
        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [handMade] } });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService().UpdateAsync(CreateSite(), site));
        Assert.Contains("not found", exception.Message, StringComparison.Ordinal);

        _dsmSession.Verify(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyUpdateParameters>()), Times.Never);
    }

    [Fact]
    public async Task UpdateAsync_WhenDsmRefusesTheList_SaysDsmRefused_NotThatTheRuleIsGone()
    {
        // Read as an empty list, the refusal became "not found, you may need to recreate it" in the log
        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = false });

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService().UpdateAsync(CreateSite(), CreateSite()));
    }

    #endregion

    #region DeleteAsync

    [Fact]
    public async Task DeleteAsync_ExistingProxy_DeletesSuccessfully()
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();
        var proxyUuid = Guid.NewGuid();
        var existingProxy = CreateProxy(uuid: proxyUuid);

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [existingProxy] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyDeleteParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        // Act
        await service.DeleteAsync(site);

        // Assert
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);

        _dsmSession.Verify(
            s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyDeleteParameters>()),
            Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_ARuleThePackageDidNotCreate_IsLeftAlone()
    {
        var handMade = CreateProxy() with { Description = "Made in DSM" };
        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [handMade] } });

        await CreateService().DeleteAsync(CreateSite());

        _dsmSession.Verify(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyDeleteParameters>()), Times.Never);
    }

    [Fact]
    public async Task DeleteAsync_NotFound_IsGraceful()
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [] } });

        // Act - should not throw
        await service.DeleteAsync(site);

        // Assert - no delete call should be made
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);

        _dsmSession.Verify(
            s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyDeleteParameters>()),
            Times.Never);
    }

    [Fact]
    public async Task DeleteAsync_WhenDsmRefusesTheList_SaysSoAndFails()
    {
        // A refused list must not make the deletion a quiet no-op: the DSM client's own line leaves the severity to callers.
        // Logged only, it still read as no rule to delete: the site went, its rule stayed, and the user was told nothing
        var recorder = new CapturingLogger<ReverseProxyManagerService>();
        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = false, Error = new ApiError { Code = PermissionDeniedCode } });

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ReverseProxyManagerService(recorder, _dsmSession.Object).DeleteAsync(CreateSite()));

        Assert.Single(recorder.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains($"{PermissionDeniedCode}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteAsync_AlreadyDeletedExternally_IsGraceful()
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();
        var proxyUuid = Guid.NewGuid();
        var existingProxy = CreateProxy(uuid: proxyUuid);

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [existingProxy] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyDeleteParameters>()))
            .ReturnsAsync(new ApiResponseBase<object>
            {
                Success = false,
                Error = new ApiError { Code = ReverseProxyManagerService.ErrorCodeNotFound }
            });

        // Act - should not throw
        await service.DeleteAsync(site);

        // Assert - delete was attempted
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);

        _dsmSession.Verify(
            s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyDeleteParameters>()),
            Times.Once);
    }

    #endregion
}
