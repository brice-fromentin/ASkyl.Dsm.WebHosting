namespace Askyl.Dsm.WebHosting.Constants.Application;

/// <summary>
/// Markers of <c>dotnet --info</c> output, parsed by VersionsDetectorService.
/// </summary>
public static class DotnetInfoParserConstants
{
    #region Section Headers

    public const string SdkSectionHeader = ".NET SDKs installed:";

    public const string RuntimeSectionHeader = ".NET runtimes installed:";

    public const string MainSdkSectionHeader = ".NET SDK:";

    #endregion

    #region Framework Type Identifiers

    /// <summary>
    /// Sorted and shown first.
    /// </summary>
    public const string FrameworkTypeMainSdk = "SDK (Main)";

    public const string FrameworkTypeSdk = "SDK";

    public const string FrameworkTypeRuntime = "Runtime";

    public const string FrameworkTypeAspNetCore = "ASP.NET Core";

    #endregion

    #region Product Name Identifiers

    public const string AspNetCoreProductName = "Microsoft.AspNetCore.App";

    public const string NetCoreProductName = "Microsoft.NETCore.App";

    #endregion

    #region Version Line Prefixes

    /// <summary>
    /// In the main SDK section.
    /// </summary>
    public const string VersionLinePrefix = "Version:";

    #endregion
}
