using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Microsoft.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Authorization;

/// <summary>
/// The pages a visitor without a session may open; every other page needs one.
/// </summary>
public static class PageAccess
{
    #region Constants

    // The login page, which also shows the DSM diagnostic
    static readonly string[] PublicPages = [ApplicationConstants.LoginPagePath];

    #endregion

    public static bool IsPublic(NavigationManager navigation) => IsPublic(navigation.ToBaseRelativePath(navigation.Uri));

    public static bool IsPublic(string baseRelativePath)
        => PublicPages.Contains(baseRelativePath.Split('?', '#')[0].Trim('/'), StringComparer.OrdinalIgnoreCase);
}
