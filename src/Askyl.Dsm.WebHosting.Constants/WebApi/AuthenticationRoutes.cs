namespace Askyl.Dsm.WebHosting.Constants.WebApi;

public static class AuthenticationRoutes
{
    public const string ControllerBaseRoute = "api/v1/authentication";

    public const string LoginRoute = "login";

    public const string LogoutRoute = "logout";

    public const string StatusRoute = "status";

    public static readonly string LoginFullRoute = String.Join("/", ControllerBaseRoute, LoginRoute);

    public static readonly string LogoutFullRoute = String.Join("/", ControllerBaseRoute, LogoutRoute);

    public static readonly string StatusFullRoute = String.Join("/", ControllerBaseRoute, StatusRoute);
}
