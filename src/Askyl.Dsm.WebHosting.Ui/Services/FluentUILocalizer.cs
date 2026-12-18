using System.Globalization;
using Askyl.Dsm.WebHosting.Globalization;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Serves FluentUI's built-in strings — message box titles and buttons, grid labels — from the application's own
/// resources, in the culture the rest of the UI uses. FluentUI 5 ships English only.
/// </summary>
/// <remarks>
/// Looked up as <see cref="FluentUIResourcePrefix"/> plus FluentUI's key; untranslated keeps English.
/// </remarks>
public sealed class FluentUILocalizer : IFluentLocalizer
{
    /// <summary>
    /// SharedResource's <c>FluentUI_MessageBox_Error</c> translates FluentUI's own <c>MessageBox_Error</c>.
    /// </summary>
    internal const string FluentUIResourcePrefix = "FluentUI_";

    /// <inheritdoc />
    public string this[string key, params object[] arguments]
    {
        get
        {
            var culture = CultureInfo.CurrentUICulture;
            var value = Localizer.SharedResource.GetString(FluentUIResourcePrefix + key, culture);

            if (value is null)
            {
                return IFluentLocalizer.GetDefault(key, arguments);
            }

            return arguments.Length == 0 ? value : String.Format(culture, value, arguments);
        }
    }
}
