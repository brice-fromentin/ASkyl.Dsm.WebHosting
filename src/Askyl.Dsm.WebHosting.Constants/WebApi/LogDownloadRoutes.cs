namespace Askyl.Dsm.WebHosting.Constants.WebApi;

public static class LogDownloadRoutes
{
    public const string ControllerBaseRoute = "api/v1/logdownload";

    public const string LogsRoute = "logs";

    public static readonly string LogsFullRoute = String.Join("/", ControllerBaseRoute, LogsRoute);
}
