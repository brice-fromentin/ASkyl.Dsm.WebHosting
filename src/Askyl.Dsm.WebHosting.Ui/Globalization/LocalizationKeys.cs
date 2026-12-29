namespace Askyl.Dsm.WebHosting.Ui.Globalization;

/// <summary>
/// Localization keys: each matches a &lt;data name="..."&gt; entry of SharedResource.resx.
/// </summary>
public static class LK
{
    public static class Common
    {
        public const string OK = "OK";
        public const string Cancel = "Cancel";
        public const string Close = "Close";
        public const string Delete = "Delete";
        public const string Refresh = "Refresh";
        public const string Size = "Common_Size";
        public const string Type = "Common_Type";
        public const string Modified = "Common_Modified";
        public const string ApplicationTitle = "Common_ApplicationTitle";
        public const string UnhandledError = "Common_UnhandledError";
        public const string Dash = "Common_Dash";
        public const string CheckMark = "Common_CheckMark";
        public const string WarningIcon = "Common_WarningIcon";
    }

    public static class Login
    {
        public const string PageTitle = "Login_PageTitle";
        public const string DialogTitle = "Login_DialogTitle";
        public const string LoginLabel = "Login_LoginLabel";
        public const string PasswordLabel = "Login_PasswordLabel";
        public const string OTPLabel = "Login_OTPLabel";
        public const string Authenticating = "Login_Authenticating";
        public const string InsecureTitle = "Login_InsecureTitle";
        public const string InsecureBody = "Login_InsecureBody";
        public const string OpenSecureVersion = "Login_OpenSecureVersion";
        public const string InsecureIcon = "Login_InsecureIcon";
    }

    public static class Diagnostic
    {
        public const string Unavailable = "Diagnostic_Unavailable";
        public const string DsmUnreachable = "Diagnostic_DsmUnreachable";
        public const string Title = "Diagnostic_Title";
        public const string Intro = "Diagnostic_Intro";
        public const string CheckedAt = "Diagnostic_CheckedAt";
        public const string Recheck = "Diagnostic_Recheck";
        public const string Checking = "Diagnostic_Checking";
        public const string StatusPassed = "Diagnostic_StatusPassed";
        public const string StatusFailed = "Diagnostic_StatusFailed";
        public const string StatusSkipped = "Diagnostic_StatusSkipped";
        public const string CheckPortAnswers = "Diagnostic_CheckPortAnswers";
        public const string CheckConnectionTrusted = "Diagnostic_CheckConnectionTrusted";
        public const string CheckApiAnswers = "Diagnostic_CheckApiAnswers";
        public const string FailurePortRefused = "Diagnostic_FailurePortRefused";
        public const string FailurePortTimedOut = "Diagnostic_FailurePortTimedOut";
        public const string FailureNotTrusted = "Diagnostic_FailureNotTrusted";
        public const string FailureHandshakeFailed = "Diagnostic_FailureHandshakeFailed";
        public const string FailureUnexpectedResponse = "Diagnostic_FailureUnexpectedResponse";
        public const string FailureNoResponse = "Diagnostic_FailureNoResponse";
        public const string FailureUnexpected = "Diagnostic_FailureUnexpected";
    }

    public static class Home
    {
        public const string PageTitle = "Home_PageTitle";
        public const string AddButton = "Home_AddButton";
        public const string EditButton = "Home_EditButton";
        public const string StartButton = "Home_StartButton";
        public const string StopButton = "Home_StopButton";
        public const string DotnetVersionButton = "Home_DotnetVersionButton";
        public const string AspNetOnlineButton = "Home_AspNetOnlineButton";
        public const string LicensesButton = "Home_LicensesButton";
        public const string DownloadLogsButton = "Home_DownloadLogsButton";
        public const string LogoutButton = "Home_LogoutButton";
        public const string GridColumnName = "Home_GridColumnName";
        public const string GridColumnPath = "Home_GridColumnPath";
        public const string GridColumnFramework = "Home_GridColumnFramework";
        public const string GridColumnInternalPort = "Home_GridColumnInternalPort";
        public const string GridColumnState = "Home_GridColumnState";
        public const string StateRunning = "Home_StateRunning";
        public const string StateStopped = "Home_StateStopped";
        public const string LoadingWebsites = "Home_LoadingWebsites";
        public const string DeleteConfirmation = "Home_DeleteConfirmation";
        public const string ErrorDeleting = "Home_ErrorDeleting";
        public const string ReverseProxyRuleLeft = "Home_ReverseProxyRuleLeft";
        public const string SiteAccountLeft = "Home_SiteAccountLeft";
        public const string ErrorStarting = "Home_ErrorStarting";
        public const string ErrorStopping = "Home_ErrorStopping";
        public const string ErrorLoggingOut = "Home_ErrorLoggingOut";
    }

    public static class NotFound
    {
        public const string PageTitle = "NotFound_PageTitle";
        public const string Content = "NotFound_Content";
        public const string GoHome = "NotFound_GoHome";
    }

    public static class WebsiteConfig
    {
        public const string EditTitle = "WebsiteConfig_EditTitle";
        public const string AddTitle = "WebsiteConfig_AddTitle";
        public const string AccountDescription = "WebsiteConfig_AccountDescription";
        public const string AllFieldsRequired = "WebsiteConfig_AllFieldsRequired";
        public const string HostedSiteRightsNotice = "WebsiteConfig_HostedSiteRightsNotice";
        public const string NameLabel = "WebsiteConfig_NameLabel";
        public const string AppSettingsSection = "WebsiteConfig_AppSettingsSection";
        public const string AppPathLabel = "WebsiteConfig_AppPathLabel";
        public const string BrowseButton = "WebsiteConfig_BrowseButton";
        public const string EnvironmentLabel = "WebsiteConfig_EnvironmentLabel";
        public const string EnvironmentHelp = "WebsiteConfig_EnvironmentHelp";
        public const string EnvironmentVariablesLabel = "WebsiteConfig_EnvironmentVariablesLabel";
        public const string EnvironmentVariablesHelp = "WebsiteConfig_EnvironmentVariablesHelp";
        public const string InternalPortInfo = "WebsiteConfig_InternalPortInfo";
        public const string ShutdownTimeoutLabel = "WebsiteConfig_ShutdownTimeoutLabel";
        public const string ShutdownTimeoutHelp = "WebsiteConfig_ShutdownTimeoutHelp";
        public const string EnabledLabel = "WebsiteConfig_EnabledLabel";
        public const string AutoStartLabel = "WebsiteConfig_AutoStartLabel";
        public const string ReverseProxySection = "WebsiteConfig_ReverseProxySection";
        public const string HostnameLabel = "WebsiteConfig_HostnameLabel";
        public const string HostnameHelp = "WebsiteConfig_HostnameHelp";
        public const string ProtocolLabel = "WebsiteConfig_ProtocolLabel";
        public const string PublicPortLabel = "WebsiteConfig_PublicPortLabel";
        public const string PublicPortHelp = "WebsiteConfig_PublicPortHelp";
        public const string PublicAddressInfo = "WebsiteConfig_PublicAddressInfo";
        public const string EnableHSTSLabel = "WebsiteConfig_EnableHSTSLabel";
        public const string CertificateLabel = "WebsiteConfig_CertificateLabel";
        public const string CertificateHelp = "WebsiteConfig_CertificateHelp";
        public const string CertificateDefault = "WebsiteConfig_CertificateDefault";
        public const string CertificateExpires = "WebsiteConfig_CertificateExpires";
        public const string CertificatesUnreadable = "WebsiteConfig_CertificatesUnreadable";
        public const string CertificateNotAssigned = "WebsiteConfig_CertificateNotAssigned";
        public const string UpdateButton = "WebsiteConfig_UpdateButton";
        public const string CreateButton = "WebsiteConfig_CreateButton";
        public const string FrameworkNotInstalled = "WebsiteConfig_FrameworkNotInstalled";
        public const string RuntimeUndetectable = "WebsiteConfig_RuntimeUndetectable";
        public const string SavedNotStarted = "WebsiteConfig_SavedNotStarted";
        public const string ErrorModifying = "WebsiteConfig_ErrorModifying";
        public const string ActionUpdating = "WebsiteConfig_ActionUpdating";
        public const string ActionCreating = "WebsiteConfig_ActionCreating";
        public const string ProtocolHttp = "WebsiteConfig_ProtocolHttp";
        public const string ProtocolHttps = "WebsiteConfig_ProtocolHttps";
    }

    public static class AspNetReleases
    {
        public const string DialogTitle = "AspNetReleases_DialogTitle";
        public const string ChannelLabel = "AspNetReleases_ChannelLabel";
        public const string SelectVersion = "AspNetReleases_SelectVersion";
        public const string InstallVersion = "AspNetReleases_InstallVersion";
        public const string UninstallVersion = "AspNetReleases_UninstallVersion";
        public const string GridColumnVersion = "AspNetReleases_GridColumnVersion";
        public const string GridColumnInstalled = "AspNetReleases_GridColumnInstalled";
        public const string GridColumnSecurity = "AspNetReleases_GridColumnSecurity";
        public const string GridColumnRelease = "AspNetReleases_GridColumnRelease";
        public const string InstallationError = "AspNetReleases_InstallationError";
        public const string UninstallConfirmation = "AspNetReleases_UninstallConfirmation";
        public const string UninstallSitesNeedChannel = "AspNetReleases_UninstallSitesNeedChannel";
        public const string UninstallationError = "AspNetReleases_UninstallationError";
    }

    public static class DotnetVersions
    {
        public const string DialogTitle = "DotnetVersions_DialogTitle";
        public const string Searching = "DotnetVersions_Searching";
        public const string NotFound = "DotnetVersions_NotFound";
        public const string FailedToLoad = "DotnetVersions_FailedToLoad";
        public const string ErrorSearching = "DotnetVersions_ErrorSearching";
    }

    public static class Licenses
    {
        public const string DialogTitle = "Licenses_DialogTitle";
        public const string Loading = "Licenses_Loading";
    }

    public static class FileSelection
    {
        public const string DialogTitle = "FileSelection_DialogTitle";
        public const string SelectFile = "FileSelection_SelectFile";
        public const string NoFilesFound = "FileSelection_NoFilesFound";
        public const string SelectFolder = "FileSelection_SelectFolder";
        public const string Directory = "FileSelection_Directory";
        public const string File = "FileSelection_File";
    }

    public static class AutoDataGrid
    {
        public const string Empty = "AutoDataGrid_Empty";
        public const string ItemsCount = "AutoDataGrid_ItemsCount";
    }

    public static class Loading
    {
        public const string SharedFolders = "Loading_SharedFolders";
        public const string DirectoryContents = "Loading_DirectoryContents";
        public const string AssigningCertificate = "Loading_AssigningCertificate";
        public const string Installing = "Loading_Installing";
        public const string Channels = "Loading_Channels";
        public const string Releases = "Loading_Releases";
        public const string Uninstalling = "Loading_Uninstalling";
        public const string DeletingWebsite = "Loading_DeletingWebsite";
        public const string StartingWebsite = "Loading_StartingWebsite";
        public const string StoppingWebsite = "Loading_StoppingWebsite";
        public const string UpdatingWebsite = "Loading_UpdatingWebsite";
        public const string CreatingWebsite = "Loading_CreatingWebsite";
        public const string PreparingAccount = "Loading_PreparingAccount";
        public const string SavingRule = "Loading_SavingRule";
        public const string DeletingRule = "Loading_DeletingRule";
        public const string DeletingAccount = "Loading_DeletingAccount";
        public const string LoggingOut = "Loading_LoggingOut";
        public const string Page = "Loading_Page";
        public const string StillWorking = "Loading_StillWorking";
    }

    public static class Error
    {
        public const string AuthenticationFailed = "Error_AuthenticationFailed";
        public const string AdministratorRequired = "Error_AdministratorRequired";
        public const string OperationFailed = "Error_OperationFailed";
        public const string DotnetReleaseServiceUnreachable = "Error_DotnetReleaseServiceUnreachable";
        public const string RateLimitExceeded = "Error_RateLimitExceeded";
        public const string LoginBlockedForTheHour = "Error_LoginBlockedForTheHour";
        public const string FailedToLoadWebsites = "Error_FailedToLoadWebsites";
        public const string FailedToDeleteWebsite = "Error_FailedToDeleteWebsite";
        public const string FailedToStartWebsite = "Error_FailedToStartWebsite";
        public const string FailedToStopWebsite = "Error_FailedToStopWebsite";
        public const string FailedToLogout = "Error_FailedToLogout";
        public const string FailedToLoadSharedFolders = "Error_FailedToLoadSharedFolders";
        public const string FailedToLoadDirectoryContents = "Error_FailedToLoadDirectoryContents";
        public const string FailedToLoadChannels = "Error_FailedToLoadChannels";
        public const string FailedToLoadReleases = "Error_FailedToLoadReleases";
        public const string Unknown = "Error_Unknown";
        public const string ApplicationPathRequired = "Error_ApplicationPathRequired";
        public const string InstallationFailed = "Error_InstallationFailed";
        public const string UninstallationFailed = "Error_UninstallationFailed";
        public const string SiteConfigUpdating = "Error_SiteConfigUpdating";
        public const string SiteAlreadyRunning = "Error_SiteAlreadyRunning";
        public const string SiteDisabled = "Error_SiteDisabled";
        public const string ApplicationBinaryNotFound = "Error_ApplicationBinaryNotFound";
        public const string ApplicationNotReadable = "Error_ApplicationNotReadable";
        public const string SiteAccessGrantFailed = "Error_SiteAccessGrantFailed";
        public const string SiteFolderNotAcl = "Error_SiteFolderNotAcl";
        public const string SiteFolderUnsuitable = "Error_SiteFolderUnsuitable";
        public const string SiteFolderShared = "Error_SiteFolderShared";
        public const string SiteAccountFailed = "Error_SiteAccountFailed";
        public const string SitesTaskMissing = "Error_SitesTaskMissing";
        public const string RuntimeNotInstalled = "Error_RuntimeNotInstalled";
        public const string RuntimeKeptOnPurpose = "Error_RuntimeKeptOnPurpose";
        public const string InstanceNotFound = "Error_InstanceNotFound";
        public const string SiteNotFound = "Error_SiteNotFound";
        public const string SessionExpired = "Error_SessionExpired";
        public const string FailedToCreateReverseProxy = "Error_FailedToCreateReverseProxy";
        public const string FailedToUpdateReverseProxy = "Error_FailedToUpdateReverseProxy";
        public const string ReverseProxyRuleShared = "Error_ReverseProxyRuleShared";
        public const string SiteNameInUse = "Error_SiteNameInUse";
        public const string NoFreeInternalPort = "Error_NoFreeInternalPort";
        public const string SitesNotLoaded = "Error_SitesNotLoaded";
    }

    public static class Success
    {
        public const string InstallationCompleted = "Success_InstallationCompleted";
        public const string LogoutSuccessful = "Success_LogoutSuccessful";
        public const string UninstallationCompleted = "Success_UninstallationCompleted";
    }

    /// <summary>Server-side validation messages not tied to a model.</summary>
    public static class Validation
    {
        public const string PathTraversalDetected = "Validation_PathTraversalDetected";
        public const string InvalidVersionFormat = "Validation_InvalidVersionFormat";
        public const string VersionRequired = "Validation_VersionRequired";
        public const string EnvVarKeyRequired = "Validation_EnvVarKeyRequired";
        public const string EnvVarKeyTooLong = "Validation_EnvVarKeyTooLong";
        public const string EnvVarValueTooLong = "Validation_EnvVarValueTooLong";
        public const string EnvVarSetByPackage = "Validation_EnvVarSetByPackage";
    }

    /// <summary>Validation messages.</summary>
    public static class WebSiteConfiguration
    {
        public const string NameRequired = "WebSiteConfiguration_NameRequired";
        public const string NameLength = "WebSiteConfiguration_NameLength";
        public const string ApplicationPathRequired = "WebSiteConfiguration_ApplicationPathRequired";
        public const string PublicPortRequired = "WebSiteConfiguration_PublicPortRequired";
        public const string PublicPortRange = "WebSiteConfiguration_PublicPortRange";
        public const string PublicPortReserved = "WebSiteConfiguration_PublicPortReserved";
        public const string EnvironmentRequired = "WebSiteConfiguration_EnvironmentRequired";
        public const string ProcessTimeoutRange = "WebSiteConfiguration_ProcessTimeoutRange";
        public const string HostNameRequired = "WebSiteConfiguration_HostNameRequired";
        public const string InvalidHostName = "WebSiteConfiguration_InvalidHostName";
        public const string InvalidPath = "WebSiteConfiguration_InvalidPath";
    }

    /// <summary>Validation messages.</summary>
    public static class LoginCredentials
    {
        public const string LoginRequired = "LoginCredentials_LoginRequired";
        public const string PasswordRequired = "LoginCredentials_PasswordRequired";
    }

    /// <summary>The reconnection modal.</summary>
    public static class Reconnect
    {
        public const string Rejoining = "Reconnect_Rejoining";
        public const string RetryPrefix = "Reconnect_RetryPrefix";
        public const string RetrySuffix = "Reconnect_RetrySuffix";
        public const string Failed = "Reconnect_Failed";
        public const string RetryOrReload = "Reconnect_RetryOrReload";
        public const string Retry = "Reconnect_Retry";
        public const string Paused = "Reconnect_Paused";
        public const string ResumeFailed = "Reconnect_ResumeFailed";
        public const string Resume = "Reconnect_Resume";
    }
}
