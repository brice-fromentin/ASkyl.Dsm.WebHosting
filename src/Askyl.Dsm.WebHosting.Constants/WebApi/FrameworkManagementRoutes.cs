namespace Askyl.Dsm.WebHosting.Constants.WebApi;

public static class FrameworkManagementRoutes
{
    public const string ControllerBaseRoute = "api/v1/frameworks";

    public const string InstallRoute = "install";

    public const string UninstallRoute = "uninstall";

    public static readonly string InstallFullRoute = String.Join("/", ControllerBaseRoute, InstallRoute);

    public static string UninstallWithVersionFullRoute(string version) => String.Join("/", ControllerBaseRoute, UninstallRoute, version);
}
