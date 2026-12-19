using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Extensions;

/// <summary>
/// Registers FluentUI with the defaults this application's layouts were designed for.
/// </summary>
public static class FluentUIServiceCollectionExtensions
{
    #region Constants

    /// <summary>
    /// FluentStack's item gap: FluentUI 4 applied it by default, FluentUI 5 applies none.
    /// </summary>
    internal const string StackGap = "10px";

    #endregion

    extension(IServiceCollection services)
    {
        /// <summary>
        /// Adds FluentUI with FluentUI 4's default FluentStack gap, no field margin of its own (a form's stacks space it)
        /// and translated built-in strings; the rendering tests call it too, so they render what the application renders.
        /// </summary>
        public IServiceCollection AddFluentUIComponentsWithDefaults()
            => services.AddFluentUIComponents(configuration =>
            {
                configuration.DefaultValues.For<FluentStack>().Set(stack => stack.HorizontalGap, StackGap);
                configuration.DefaultValues.For<FluentStack>().Set(stack => stack.VerticalGap, StackGap);
                // No 12px margin of a labelled field's own: added to a stack's gap around fields only, it spaced a form unevenly.
                // Every form's stacks do all its spacing (LayoutConstants.FieldGap and SectionGap)
                configuration.DefaultStyles.FluentFieldClass = String.Empty;
                configuration.Localizer = new FluentUILocalizer();
            });
    }
}
