using System.Globalization;
using System.Resources;

namespace Askyl.Dsm.WebHosting.Ui.Globalization;

/// <summary>
/// Resource lookup; extra arguments format the string.
/// </summary>
public interface ILocalizer
{
    /// <summary>
    /// The text in the current UI culture, formatted with <paramref name="arguments"/>; the key in brackets when it is missing.
    /// </summary>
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
            "Askyl.Dsm.WebHosting.Ui.Globalization.Resources.SharedResource",
            typeof(Resources.SharedResource).Assembly);
    }

    public static ResourceManager SharedResource { get; }

    /// <summary>
    /// The resource in the current UI culture, formatted with <paramref name="arguments"/>; null when the key is missing.
    /// </summary>
    public static string? Find(string name, params object[] arguments)
    {
        var culture = CultureInfo.CurrentUICulture;
        var value = SharedResource.GetString(name, culture);

        return value is null || arguments.Length == 0 ? value : String.Format(culture, value, arguments);
    }

    /// <inheritdoc />
    public string this[string name, params object[] arguments] => Find(name, arguments) ?? $"[{name}]";
}
