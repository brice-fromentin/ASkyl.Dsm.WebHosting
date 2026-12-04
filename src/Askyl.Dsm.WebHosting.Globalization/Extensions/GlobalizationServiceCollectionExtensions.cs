using Microsoft.Extensions.DependencyInjection;

namespace Askyl.Dsm.WebHosting.Globalization.Extensions;

public static class GlobalizationServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers <see cref="ILocalizer"/>; called by both the server's and the client's <c>Program.cs</c>.
        /// </summary>
        public IServiceCollection AddGlobalization()
        {
            services.AddSingleton<ILocalizer>(new Localizer());

            return services;
        }
    }
}
