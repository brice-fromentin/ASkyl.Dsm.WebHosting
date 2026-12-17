using System.Globalization;
using Askyl.Dsm.WebHosting.Data.Contracts;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Placeholder until the per-circuit culture lands: the WebAssembly manager set the process-wide default, which on the
/// server would switch every administrator's language at once. Its members are intentionally inert; Task 6 removes it.
/// </summary>
public sealed class CircuitCultureManager : ICultureManager
{
    public CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;

    public CultureInfo CurrentCulture => CultureInfo.CurrentCulture;

    public void InitializeFromLogin(string? culture, string? dateFormat, string? timeFormat)
    {
    }

    public void ResetToSystem()
    {
    }
}
