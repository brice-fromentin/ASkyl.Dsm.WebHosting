using System.Net.Http.Headers;
using Askyl.Dsm.WebHosting.Data.Contracts;

namespace Askyl.Dsm.WebHosting.Ui.Client.Services;

/// <summary>
/// Sends the client's culture as <c>Accept-Language</c>, which the server's <c>RequestLocalizationMiddleware</c> applies.
/// </summary>
public class AcceptLanguageHandler(ICultureManager cultureManager) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.AcceptLanguage.Clear();
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(cultureManager.CurrentUICulture.Name));

        return base.SendAsync(request, cancellationToken);
    }
}
