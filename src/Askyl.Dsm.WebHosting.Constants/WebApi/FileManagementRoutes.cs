namespace Askyl.Dsm.WebHosting.Constants.WebApi;

public static class FileManagementRoutes
{
    public const string ControllerBaseRoute = "api/v1/files";

    public const string SharedFoldersRoute = "shared-folders";

    public const string DirectoryContentsRoute = "directory";

    /// <summary>
    /// Grants DSM's http group the access a site's folder needs.
    /// </summary>
    public const string SiteAccessRoute = "site-access";

    public static readonly string SharedFoldersFullRoute = String.Join("/", ControllerBaseRoute, SharedFoldersRoute);

    public static readonly string DirectoryContentsFullRoute = String.Join("/", ControllerBaseRoute, DirectoryContentsRoute);

    public static readonly string SiteAccessFullRoute = String.Join("/", ControllerBaseRoute, SiteAccessRoute);
}
