using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.ReverseProxy;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Data.Exceptions;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Regression tests verifying ReverseProxyManagerService correctly delegates to IDsmSession.
/// Ensures the refactored session architecture (P5/P6) is working correctly.
/// </summary>
public class ReverseProxyManagerServiceTests
{
    readonly Mock<IDsmSession> _dsmSession;
    readonly Mock<ILogger<ILogReverseProxyManagerService>> _logger;

    public ReverseProxyManagerServiceTests()
    {
        _dsmSession = new Mock<IDsmSession>();
        _logger = new Mock<ILogger<ILogReverseProxyManagerService>>();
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

    ReverseProxy CreateProxy(Guid? uuid = null)
    {
        return new ReverseProxy
        {
            UUID = uuid ?? Guid.NewGuid(),
            Description = "ADWH:TestSite",
            Frontend = new ReverseProxyFrontend("test.local", 443, (int)ProtocolType.HTTPS, new ReverseProxyHttps(false)),
            Backend = new ReverseProxyBackend(NetworkConstants.Localhost, 5001, (int)ProtocolType.HTTP)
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
            .Setup(s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyCreateParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        // Act
        await service.CreateAsync(site);

        // Assert
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Exactly(2));

        _dsmSession.Verify(
            s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyCreateParameters>()),
            Times.Once);
    }

    [Fact]
    public async Task CreateAsync_AlreadyExists_IsIdempotent()
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();
        var existingProxy = CreateProxy(uuid: Guid.NewGuid());

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [existingProxy] } });

        // Act
        await service.CreateAsync(site);

        // Assert - no create call should be made
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);

        _dsmSession.Verify(
            s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyCreateParameters>()),
            Times.Never);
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
            .Setup(s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyCreateParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = false, Error = new ApiError { Code = -1 } });

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(site));

        // Assert - List was called once (before create attempt; create fails so verification List is not reached)
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);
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
            .Setup(s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyUpdateParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        // Act
        await service.UpdateAsync(site, site);

        // Assert
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);

        _dsmSession.Verify(
            s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyUpdateParameters>()),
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
        await Assert.ThrowsAsync<ReverseProxyNotFoundException>(() => service.UpdateAsync(site, site));

        // Assert - no update call should be made
        _dsmSession.Verify(
            s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyUpdateParameters>()),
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
        // A rule made by hand can hold the new values: it is not the site's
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
            .Setup(s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyUpdateParameters>()))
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
            .Setup(s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyDeleteParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = true });

        // Act
        await service.DeleteAsync(site);

        // Assert
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);

        _dsmSession.Verify(
            s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyDeleteParameters>()),
            Times.Once);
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
            s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyDeleteParameters>()),
            Times.Never);
    }

    [Fact]
    public async Task DeleteAsync_WhenDsmRefusesTheList_SaysSo()
    {
        // The list fell back to empty without a word: the deletion became a quiet no-op, and the only trace was the
        // DSM client's own line, which leaves the severity to its callers
        var recorder = new CapturingLogger<ILogReverseProxyManagerService>();
        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = false, Error = new ApiError { Code = DsmConstants.ErrorCodePermissionDenied } });

        await new ReverseProxyManagerService(recorder, _dsmSession.Object).DeleteAsync(CreateSite());

        Assert.Single(recorder.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains($"{DsmConstants.ErrorCodePermissionDenied}", StringComparison.Ordinal));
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
            .Setup(s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyDeleteParameters>()))
            .ReturnsAsync(new ApiResponseBase<object>
            {
                Success = false,
                Error = new ApiError { Code = ReverseProxyConstants.ErrorCodeNotFound }
            });

        // Act - should not throw
        await service.DeleteAsync(site);

        // Assert - delete was attempted
        _dsmSession.Verify(
            s => s.ExecuteAsync<ReverseProxyListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.AppPortal.ReverseProxy" && p.Method == "list")),
            Times.Once);

        _dsmSession.Verify(
            s => s.ExecuteSimpleAsync(It.IsAny<ReverseProxyDeleteParameters>()),
            Times.Once);
    }

    #endregion
}
