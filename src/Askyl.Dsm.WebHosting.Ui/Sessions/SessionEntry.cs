namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// What a signed-in session holds on the server; the browser holds only the identifier that finds it.
/// </summary>
public sealed record SessionEntry(string Sid, string Username, string? UserLanguage, string? UserDateFormat, string? UserTimeFormat);
