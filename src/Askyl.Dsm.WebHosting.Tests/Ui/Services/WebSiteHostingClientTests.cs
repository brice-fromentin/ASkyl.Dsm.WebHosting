using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Ui.Client.Services;
using Moq;
using Moq.Protected;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Which browser client each site operation goes through: the ordinary one gives up after 25 s, while a stop may wait
/// for the site's whole shutdown timeout.
/// </summary>
public sealed class WebSiteHostingClientTests : IDisposable
{
    readonly List<string> _ordinary = [];
    readonly List<string> _siteOperation = [];
    readonly HttpClient _ordinaryClient;
    readonly HttpClient _siteOperationClient;
    readonly WebSiteHostingService _service;

    public WebSiteHostingClientTests()
    {
        _ordinaryClient = Recording(_ordinary);
        _siteOperationClient = Recording(_siteOperation);

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(ApplicationConstants.HttpClientName)).Returns(_ordinaryClient);
        factory.Setup(f => f.CreateClient(ApplicationConstants.SiteOperationHttpClientName)).Returns(_siteOperationClient);

        _service = new WebSiteHostingService(factory.Object, Mock.Of<ILocalizer>());
    }

    public void Dispose()
    {
        _ordinaryClient.Dispose();
        _siteOperationClient.Dispose();
    }

    [Fact]
    public async Task WhatMayWaitForAStop_GoesThroughTheSiteOperationClient()
    {
        await _service.StopWebsiteAsync(Guid.NewGuid());
        await _service.UpdateWebsiteAsync(new WebSiteConfiguration());
        await _service.RemoveWebsiteAsync(Guid.NewGuid());

        Assert.Equal(3, _siteOperation.Count);
        Assert.Empty(_ordinary);
    }

    [Fact]
    public async Task WhatNeverWaitsForAStop_KeepsTheOrdinaryClient()
    {
        await _service.GetAllWebsitesAsync();
        await _service.AddWebsiteAsync(new WebSiteConfiguration());
        await _service.StartWebsiteAsync(Guid.NewGuid());

        Assert.Equal(3, _ordinary.Count);
        Assert.Empty(_siteOperation);
    }

    [Fact]
    public void TheSiteOperationWait_OutlastsTheLongestShutdownAndTheHostsMargin()
        => Assert.True(ApplicationConstants.SiteOperationTimeoutSeconds > WebSiteConstants.MaxProcessTimeoutSeconds + WebSiteConstants.HostShutdownMarginSeconds);

    static HttpClient Recording(List<string> requests)
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback((HttpRequestMessage request, CancellationToken _) => requests.Add(request.RequestUri!.AbsolutePath))
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        return new HttpClient(handler.Object) { BaseAddress = new Uri("https://localhost/adwh/") };
    }
}
