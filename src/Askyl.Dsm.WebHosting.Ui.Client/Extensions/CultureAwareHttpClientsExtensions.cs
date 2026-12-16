using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Client.Services;

namespace Askyl.Dsm.WebHosting.Ui.Client.Extensions;

/// <summary>
/// Registers the culture manager and the browser's HTTP clients, which send its culture as Accept-Language.
/// </summary>
public static class CultureAwareHttpClientsExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Adds the culture manager and both named clients against <paramref name="baseAddress"/>, the page's /adwh/ base;
        /// the wiring tests call it too, so they test what the application registers.
        /// </summary>
        public IServiceCollection AddCultureAwareHttpClients(Uri baseAddress)
        {
            // One for the application: IHttpClientFactory builds each handler in a scope of its own, where a scoped manager
            // was a second one that reapplied the system culture at the next request and sent it as Accept-Language
            services.AddSingleton<ICultureManager, CultureManager>();
            services.AddTransient<AcceptLanguageHandler>();

            // The server strips the /adwh path base before routing /api/...
            services.AddHttpClient(ApplicationConstants.HttpClientName, client =>
            {
                client.BaseAddress = baseAddress;
                client.Timeout = TimeSpan.FromSeconds(ApplicationConstants.HttpClientTimeoutSeconds);
            })
            .AddHttpMessageHandler<AcceptLanguageHandler>();

            // The same, with a wait that outlasts a site's longest shutdown: given up after 25 s, a stop still running read as failed
            services.AddHttpClient(ApplicationConstants.SiteOperationHttpClientName, client =>
            {
                client.BaseAddress = baseAddress;
                client.Timeout = TimeSpan.FromSeconds(ApplicationConstants.SiteOperationTimeoutSeconds);
            })
            .AddHttpMessageHandler<AcceptLanguageHandler>();

            return services;
        }
    }
}
