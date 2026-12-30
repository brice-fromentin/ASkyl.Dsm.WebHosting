namespace Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;

public static class ApiConstants
{
    #region API Names — Core

    public const string Info = "SYNO.API.Info";
    public const string Auth = "SYNO.API.Auth";

    #endregion

    #region API Names — FileStation

    public const string FileStationList = "SYNO.FileStation.List";

    #endregion

    #region API Names — Core System

    public const string CoreAcl = "SYNO.Core.ACL";
    public const string CoreUser = "SYNO.Core.User";
    public const string CoreUserSettings = "SYNO.Core.UserSettings";
    public const string CoreEventScheduler = "SYNO.Core.EventScheduler";
    public const string CoreSharePermission = "SYNO.Core.Share.Permission";
    public const string CoreCertificateCrt = "SYNO.Core.Certificate.CRT";
    public const string CoreCertificateService = "SYNO.Core.Certificate.Service";

    #endregion

    #region API Names — AppPortal

    public const string AppPortalReverseProxy = "SYNO.Core.AppPortal.ReverseProxy";

    #endregion

    #region Methods

    public const string MethodGet = "get";
    public const string MethodList = "list";
    public const string MethodSet = "set";
    public const string MethodCreate = "create";
    public const string MethodDelete = "delete";
    public const string MethodRun = "run";

    #endregion
}
