namespace Askyl.Dsm.WebHosting.Constants.WebApi;

public static class WebsiteHostingRoutes
{
    public const string ControllerBaseRoute = "api/v1/websites";

    #region Route Segments

    public const string AllRoute = "all";

    public const string AddRoute = "add";

    public const string UpdateRoute = "update";

    public const string RemoveRoute = "remove";

    public const string StartRoute = "start";

    public const string StopRoute = "stop";

    #endregion

    #region Computed Routes

    public static readonly string AllFullRoute = String.Join("/", ControllerBaseRoute, AllRoute);

    public static readonly string AddFullRoute = String.Join("/", ControllerBaseRoute, AddRoute);

    public static readonly string UpdateFullRoute = String.Join("/", ControllerBaseRoute, UpdateRoute);

    public static readonly string RemoveFullRoute = String.Join("/", ControllerBaseRoute, RemoveRoute);

    public static readonly string StartFullRoute = String.Join("/", ControllerBaseRoute, StartRoute);

    public static readonly string StopFullRoute = String.Join("/", ControllerBaseRoute, StopRoute);

    #endregion
}
