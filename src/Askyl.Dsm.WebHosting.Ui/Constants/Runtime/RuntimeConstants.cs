namespace Askyl.Dsm.WebHosting.Constants.Runtime;

public static class RuntimeConstants
{
    #region Architecture Identifiers

    public const string ArchitectureX64 = "x64";

    #endregion

    #region Operating System Identifiers

    public const string ArchitectureArm = "arm";

    public const string ArchitectureArm64 = "arm64";

    public const string OsLinux = "linux";

    public const string OsOsx = "osx";

    public const string OsWindows = "windows";

    #endregion

    #region Error Messages

    public const string UnableToRetrieveProductsErrorMessage = "Unable to retrieve products";

    public const string NoProductsReturnedErrorMessage = "No products returned by ProductCollection";

    public const string UnableToRetrieveReleasesErrorMessage = "Unable to retrieve releases";

    public const string ReleaseLookupTimedOutErrorMessage = "Microsoft's release index did not answer in time";

    public const string AspNetCoreRuntimeVersionNotFoundErrorMessage = "ASP.NET Core runtime version {0} not found.";

    public const string ProductVersionNotFoundErrorMessage = "Product Version {0} not found.";

    public const string ConfiguredProductVersionNotFoundErrorMessage = "Configured product Version {0} not found.";

    public const string NoReleaseFileForRuntimeIdentifierErrorMessage = "No release file found for runtime identifier {0}.";

    #endregion

    #region Version Format

    /// <summary>
    /// major.minor[.patch] with an optional prerelease suffix such as <c>-rc.2.26504.105</c>.
    /// </summary>
    /// <remarks>
    /// Guards the uninstall's recursive deletes, which build paths from it: no separator, dot-only segment or whitespace
    /// passes, and <c>\z</c> because <c>$</c> also matches before a final newline.
    /// </remarks>
    public const string VersionPattern = @"^\d+\.\d+(\.\d+)?(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?\z";

    #endregion

    #region Installed Frameworks

    /// <summary>
    /// Under the runtimes root: one folder per framework, holding one folder per installed version.
    /// </summary>
    public const string SharedFrameworksFolder = "shared";

    public const string NetCoreFrameworkName = "Microsoft.NETCore.App";

    public const string AspNetCoreFrameworkName = "Microsoft.AspNetCore.App";

    /// <summary>
    /// Under the runtimes root: the host resolver, one folder per installed version.
    /// </summary>
    public const string HostFxrFolder = "host/fxr";

    /// <summary>
    /// A version folder's name as the .NET host lists it: three numeric parts and an optional prerelease suffix.
    /// </summary>
    public const string InstalledVersionFolderPattern = @"^\d+\.\d+\.\d+(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?\z";

    #endregion
}
