namespace Askyl.Dsm.WebHosting.Constants.WebApi;

public static class DsmDiagnosticRoutes
{
    /// <summary>
    /// A GET on it returns the report.
    /// </summary>
    public const string ControllerBaseRoute = "api/v1/dsm-diagnostic";

    public const string RecheckRoute = "recheck";

    public const string ReportFullRoute = ControllerBaseRoute;

    public static readonly string RecheckFullRoute = String.Join("/", ControllerBaseRoute, RecheckRoute);
}
