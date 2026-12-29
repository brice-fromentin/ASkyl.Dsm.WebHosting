using System.Text.Json;
using System.Text.Json.Nodes;
using Askyl.Dsm.WebHosting.Ui.Components.Dialogs;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.Network;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Certificate;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Certificate;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.Certificate;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Verifies ReverseProxyManagerService drives DSM's reverse proxy rules through IDsmSession.
/// </summary>
public class ReverseProxyManagerServiceTests
{
    #region Constants

    const string AccessControlProfile = "an-access-control-profile";

    // DSM's answer to a non-administrator calling an administrator-only API
    const int PermissionDeniedCode = 105;

    const string DefaultCertificateId = "sys001";

    const string ImportedCertificateId = "imp001";

    const string BoundRule = "11111111-1111-4111-8111-111111111111";

    const string BrokenRule = "33333333-3333-4333-8333-333333333333";

    const string UnlistedRule = "22222222-2222-4222-8222-222222222222";

    // The rule's service object with every key DSM gives it, unknown to the application or not
    const string BoundService = $$"""
        { "display_name": "test.local", "isPkg": false, "multiple_cert": true, "owner": "root", "service": "{{BoundRule}}", "subscriber": "ReverseProxy", "user_setable": true }
        """;

    // The shape DSM 7.2.2 answers, its own certificate without a description; the padded one-digit day is OpenSSL's format
    const string CertificateListAnswer = $$"""
        { "success": true, "data": { "certificates": [
          { "id": "{{DefaultCertificateId}}", "desc": "", "is_default": true, "is_broken": false, "valid_till": "Oct 27 14:45:29 2027 GMT",
            "subject": { "common_name": "synology", "sub_alt_name": ["synology"] },
            "services": [
              { "display_name": "DSM Desktop Service", "display_name_i18n": "common:web_desktop", "isPkg": false, "multiple_cert": true, "owner": "root", "service": "default", "subscriber": "system", "user_setable": true },
              {{BoundService}}] },
          { "id": "{{ImportedCertificateId}}", "desc": "Example", "is_default": false, "is_broken": false, "valid_till": "Jan  1 00:00:00 2027 GMT",
            "subject": { "common_name": "site.example.com" }, "services": [] },
          { "id": "brk001", "desc": "Broken", "is_default": false, "is_broken": true, "valid_till": "", "subject": {}, "services": [{ "service": "{{BrokenRule}}", "subscriber": "ReverseProxy" }] }] } }
        """;

    #endregion

    readonly Mock<IDsmSession> _dsmSession;

    public ReverseProxyManagerServiceTests()
    {
        _dsmSession = new Mock<IDsmSession>();
    }

    ReverseProxyManagerService CreateService()
    {
        return new ReverseProxyManagerService(NullLogger<ReverseProxyManagerService>.Instance, _dsmSession.Object);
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
            Description = $"{ReverseProxyManagerService.DescriptionPrefix}TestSite",
            Frontend = new ReverseProxyFrontend("test.local", 443, (int)ProtocolType.HTTPS, new ReverseProxyHttps(false)) { Acl = AccessControlProfile },
            Backend = new ReverseProxyBackend(WebSiteConstants.SiteHost, 5001, (int)ProtocolType.HTTP)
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
        var atTheSitesAddress = CreateProxy() with { Backend = new ReverseProxyBackend(WebSiteConstants.SiteHost, 64001, (int)ProtocolType.HTTP) };
        var elsewhere = CreateProxy() with
        {
            Frontend = new ReverseProxyFrontend("other.local", 443, (int)ProtocolType.HTTPS, new ReverseProxyHttps(false)),
            Backend = new ReverseProxyBackend(WebSiteConstants.SiteHost, 64002, (int)ProtocolType.HTTP)
        };
        var foreign = elsewhere with { Description = "made in DSM", Backend = new ReverseProxyBackend(WebSiteConstants.SiteHost, 64003, (int)ProtocolType.HTTP) };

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

    [Theory]
    [InlineData(null)]                                          // The rule is there: deleted
    [InlineData(ReverseProxyManagerService.ErrorCodeNotFound)]  // Already deleted externally: no error
    public async Task DeleteAsync_ExistingProxy_DeletesIt_GracefullyIfAlreadyGone(int? errorCode)
    {
        // Arrange
        var service = CreateService();
        var site = CreateSite();
        var existingProxy = CreateProxy(uuid: Guid.NewGuid());

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [existingProxy] } });

        _dsmSession
            .Setup(s => s.ExecuteAsync<ApiResponseBase<object>>(It.IsAny<ReverseProxyDeleteParameters>()))
            .ReturnsAsync(new ApiResponseBase<object> { Success = errorCode is null, Error = errorCode is { } code ? new ApiError { Code = code } : null });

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

    [Theory]
    [InlineData(false)]  // No rule at all
    [InlineData(true)]   // Only a rule made in DSM by hand at the site's address: left alone
    public async Task DeleteAsync_WithoutARuleOfItsOwn_DeletesNothing(bool handMadeRule)
    {
        // Arrange
        List<ReverseProxy> entries = handMadeRule ? [CreateProxy() with { Description = "Made in DSM" }] : [];

        _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = entries } });

        // Act - should not throw
        await CreateService().DeleteAsync(CreateSite());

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

    #endregion

    #region Certificates

    [Fact]
    public async Task GetCertificatesAsync_ListsDsmsCertificates_AndTheOneTheRuleIsBoundTo()
    {
        SetupRules(CreateProxy(Guid.Parse(BoundRule)));
        SetupCertificates();

        var found = await CreateService().GetCertificatesAsync(CreateSite());

        // The broken one is left out
        Assert.Equal(
            [
                new DsmCertificate(DefaultCertificateId, "synology", new DateTime(2027, 10, 27, 14, 45, 29, DateTimeKind.Utc), true),
                new DsmCertificate(ImportedCertificateId, "site.example.com (Example)", new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), false)
            ],
            found.Certificates);
        Assert.Equal(DefaultCertificateId, found.BoundId);
    }

    [Fact]
    public async Task GetCertificatesAsync_KeepsABrokenCertificate_WhenTheRuleHasIt()
    {
        SetupRules(CreateProxy(Guid.Parse(BrokenRule)));
        SetupCertificates();

        var found = await CreateService().GetCertificatesAsync(CreateSite());

        Assert.Contains(found.Certificates, certificate => certificate.Id == found.BoundId);
        Assert.Equal(3, found.Certificates.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UnlistedRule)]
    public async Task GetCertificatesAsync_FailsAndSaysWhy_WhenAnHttpsSiteHasNoKnownBinding(string? rule)
    {
        // Read as no binding, a rule moved in DSM showed the default as the site's certificate
        var recorder = new CapturingLogger<ReverseProxyManagerService>();
        SetupRules(rule is null ? [] : [CreateProxy(Guid.Parse(rule))]);
        SetupCertificates();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ReverseProxyManagerService(recorder, _dsmSession.Object).GetCertificatesAsync(CreateSite()));

        Assert.Single(recorder.Entries, entry => entry.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData("Blog", "a.example", null, "a.example (Blog)")]
    [InlineData("A.example", "a.example", null, "a.example")]      // The description repeats the name
    [InlineData("", "", "san.example", "san.example")]             // Issued without a common name
    [InlineData(null, null, null, DefaultCertificateId)]
    public async Task GetCertificatesAsync_NamesACertificateByItsHostName_ThenItsDescription(string? description, string? commonName, string? alternativeName, string expected)
    {
        var certificate = new CertificateEntry
        {
            Id = DefaultCertificateId,
            Description = description,
            Subject = new() { CommonName = commonName, AlternativeNames = alternativeName is null ? null : [alternativeName] }
        };
        _dsmSession
            .Setup(s => s.ExecuteAsync<CertificateListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new CertificateListResponse { Success = true, Data = new CertificateList { Certificates = [certificate] } });

        var found = await CreateService().GetCertificatesAsync(null);

        Assert.Equal(expected, Assert.Single(found.Certificates).Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetCertificatesAsync_ReadsNoBinding_WithoutAnHttpsSite(bool httpSite)
    {
        SetupCertificates();
        var site = CreateSite();
        site.Protocol = ProtocolType.HTTP;

        var found = await CreateService().GetCertificatesAsync(httpSite ? site : null);

        Assert.Null(found.BoundId);
        Assert.Equal(2, found.Certificates.Count);
        _dsmSession.Verify(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetCertificatesAsync_Fails_WhenDsmRefusesAList(bool rulesRefused)
    {
        // Read as empty, refused rules showed the default as the site's certificate, whatever it was bound to
        if (rulesRefused)
        {
            _dsmSession
                .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
                .ReturnsAsync(new ReverseProxyListResponse { Success = false, Error = new ApiError { Code = PermissionDeniedCode } });
            SetupCertificates();
        }
        else
        {
            SetupRules(CreateProxy(Guid.Parse(BoundRule)));
            _dsmSession
                .Setup(s => s.ExecuteAsync<CertificateListResponse>(It.IsAny<IApiParameters>()))
                .ReturnsAsync(new CertificateListResponse { Success = false, Error = new ApiError { Code = PermissionDeniedCode } });
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService().GetCertificatesAsync(CreateSite()));
    }

    [Fact]
    public async Task AssignCertificateAsync_SendsTheServiceBackAsDsmGaveIt()
    {
        SetupRules(CreateProxy(Guid.Parse(BoundRule)));
        SetupCertificates();
        var sent = SetupAssignment("""{ "success": true, "data": { "restart_httpd": false } }""");

        await CreateService().AssignCertificateAsync(CreateSite(), ImportedCertificateId);

        const string expectedStart = "api=SYNO.Core.Certificate.Service&version=1&method=set&settings=";
        var form = await Assert.Single(sent).ToContent().ReadAsStringAsync();
        Assert.StartsWith(expectedStart, form, StringComparison.Ordinal);

        var settings = JsonNode.Parse(Uri.UnescapeDataString(form[expectedStart.Length..]));
        var expected = JsonNode.Parse($$"""[{ "service": {{BoundService}}, "old_id": "{{DefaultCertificateId}}", "id": "{{ImportedCertificateId}}" }]""");
        Assert.True(JsonNode.DeepEquals(expected, settings), settings?.ToJsonString());
    }

    [Fact]
    public async Task AssignCertificateAsync_SendsNothing_WhenTheRuleAlreadyHasIt()
    {
        SetupRules(CreateProxy(Guid.Parse(BoundRule)));
        SetupCertificates();
        var sent = SetupAssignment("""{ "success": true }""");

        await CreateService().AssignCertificateAsync(CreateSite(), DefaultCertificateId);

        Assert.Empty(sent);
    }

    [Theory]
    [InlineData("""{ "success": true, "data": { "err_settings": [{ "id": "imp001" }], "restart_httpd": false } }""")]
    [InlineData("""{ "success": false, "error": { "code": 5503 } }""")]
    public async Task AssignCertificateAsync_Fails_WhenDsmDoesNotAssignIt(string answer)
    {
        // DSM answers success for a certificate it does not know, and only lists the setting it refused (measured)
        SetupRules(CreateProxy(Guid.Parse(BoundRule)));
        SetupCertificates();
        var sent = SetupAssignment(answer);
        var recorder = new CapturingLogger<ReverseProxyManagerService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ReverseProxyManagerService(recorder, _dsmSession.Object).AssignCertificateAsync(CreateSite(), ImportedCertificateId));

        Assert.Single(sent);
        Assert.Single(recorder.Entries, entry => entry.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UnlistedRule)]
    public async Task AssignCertificateAsync_Fails_WithoutTheRuleOrItsService(string? rule)
    {
        SetupRules(rule is null ? [] : [CreateProxy(Guid.Parse(rule))]);
        SetupCertificates();
        var sent = SetupAssignment("""{ "success": true }""");

        var recorder = new CapturingLogger<ReverseProxyManagerService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ReverseProxyManagerService(recorder, _dsmSession.Object).AssignCertificateAsync(CreateSite(), ImportedCertificateId));

        Assert.Empty(sent);
        Assert.Single(recorder.Entries, entry => entry.Level == LogLevel.Error);
    }

    void SetupRules(params ReverseProxy[] rules)
        => _dsmSession
            .Setup(s => s.ExecuteAsync<ReverseProxyListResponse>(It.IsAny<IApiParameters>()))
            .ReturnsAsync(new ReverseProxyListResponse { Success = true, Data = new ReverseProxyList { Entries = [.. rules] } });

    void SetupCertificates()
        => _dsmSession
            .Setup(s => s.ExecuteAsync<CertificateListResponse>(It.Is<IApiParameters>(p => p.Name == "SYNO.Core.Certificate.CRT" && p.Method == "list")))
            .ReturnsAsync(() => JsonSerializer.Deserialize<CertificateListResponse>(CertificateListAnswer));

    List<CertificateServiceSetParameters> SetupAssignment(string answer)
    {
        List<CertificateServiceSetParameters> sent = [];
        _dsmSession
            .Setup(s => s.ExecuteAsync<CertificateServiceSetResponse>(It.IsAny<IApiParameters>()))
            .Callback((IApiParameters parameters, CancellationToken _) => sent.Add((CertificateServiceSetParameters)parameters))
            .ReturnsAsync(JsonSerializer.Deserialize<CertificateServiceSetResponse>(answer));

        return sent;
    }

    #endregion
}
