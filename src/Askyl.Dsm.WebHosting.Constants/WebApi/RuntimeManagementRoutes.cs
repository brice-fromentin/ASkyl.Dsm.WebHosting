namespace Askyl.Dsm.WebHosting.Constants.WebApi;

public static class RuntimeManagementRoutes
{
    public const string ControllerBaseRoute = "api/v1/runtime";

    #region Route Segments

    public const string VersionsRoute = "versions";

    public const string ChannelInstalledRoute = "channels/installed";

    public const string VersionInstalledRoute = "versions/installed";

    public const string ChannelsRoute = "channels";

    public const string ReleasesWithStatusRoute = "releases/status";

    #endregion

    #region Computed Routes

    public static readonly string VersionsFullRoute = String.Join("/", ControllerBaseRoute, VersionsRoute);

    public static string ChannelInstalledFullRoute(string productVersion) => String.Join("/", ControllerBaseRoute, ChannelInstalledRoute, productVersion);

    public static string VersionInstalledFullRoute(string version) => String.Join("/", ControllerBaseRoute, VersionInstalledRoute, version);

    public static readonly string ChannelsFullRoute = String.Join("/", ControllerBaseRoute, ChannelsRoute);

    public static string ReleasesWithStatusFullRoute(string productVersion) => String.Join("/", ControllerBaseRoute, ReleasesWithStatusRoute, productVersion);

    #endregion
}
