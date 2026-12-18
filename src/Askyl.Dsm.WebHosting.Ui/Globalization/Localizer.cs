using System.Globalization;
using System.Resources;

namespace Askyl.Dsm.WebHosting.Globalization;

/// <summary>
/// Resource lookup; extra arguments format the string.
/// </summary>
public interface ILocalizer
{
    string this[string name, params object[] arguments] { get; }
}

/// <summary>
/// <see cref="ResourceManager"/>, not IStringLocalizer, which caches the culture at construction in WASM: reading
/// <see cref="CultureInfo.CurrentUICulture"/> at each call applies a culture change after login.
/// </summary>
public sealed class Localizer : ILocalizer
{
    static Localizer()
    {
        SharedResource = new ResourceManager(
            "Askyl.Dsm.WebHosting.Globalization.Resources.SharedResource",
            typeof(Resources.SharedResource).Assembly);
    }

    public static ResourceManager SharedResource { get; }

    /// <inheritdoc />
    public string this[string name, params object[] arguments]
    {
        get
        {
            var culture = CultureInfo.CurrentUICulture;
            var value = SharedResource.GetString(name, culture) ?? $"[{name}]";

            return arguments.Length == 0 ? value : String.Format(culture, value, arguments);
        }
    }
}
