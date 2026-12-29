using Askyl.Dsm.WebHosting.Ui.Constants.DSM.FileStation;

namespace Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;

/// <summary>
/// A site's account and the application it runs: its folder is the account's to read and write, the rest of the shared
/// folder closed to it.
/// </summary>
/// <param name="ApplicationPath">The application's main file, as a share path (<c>/share/folder/App.dll</c>).</param>
/// <param name="ApplicationRealPath">The same file on its volume (<c>/volume1/share/folder/App.dll</c>).</param>
/// <param name="Account">The DSM account the site runs as.</param>
public record SiteAccessRequest(string ApplicationPath, string ApplicationRealPath, string Account)
{
    /// <summary>
    /// The shared folder holding the application.
    /// </summary>
    public string ShareName => ApplicationPath.Split(FileStationDefaults.PathSeparator, StringSplitOptions.RemoveEmptyEntries)[0];
}
