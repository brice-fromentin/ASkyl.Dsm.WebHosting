using Askyl.Dsm.WebHosting.Constants.UI;
using Askyl.Dsm.WebHosting.Ui.Client.Services;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Client.Extensions;

/// <summary>
/// Registers FluentUI with the defaults this application's layouts were designed for.
/// </summary>
public static class FluentUIServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Adds FluentUI with FluentUI 4's default FluentStack gap and translated built-in strings; the rendering tests
        /// call it too, so they render what the application renders.
        /// </summary>
        public IServiceCollection AddFluentUIComponentsWithDefaults()
            => services.AddFluentUIComponents(configuration =>
            {
                configuration.DefaultValues.For<FluentStack>().Set(stack => stack.HorizontalGap, LayoutConstants.StackGap);
                configuration.DefaultValues.For<FluentStack>().Set(stack => stack.VerticalGap, LayoutConstants.StackGap);
                configuration.Localizer = new FluentUILocalizer();
            });
    }
}
