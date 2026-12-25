using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Globalization;

namespace Askyl.Dsm.WebHosting.Data.Domain.WebSites;

/// <summary>
/// A site's configuration. Its rules serve the site dialog and the hosting service alike, through
/// <see cref="Validator.TryValidateObject(Object, ValidationContext, ICollection{ValidationResult}?)"/>.
/// </summary>
public sealed partial class WebSiteConfiguration : IValidatableObject
{
    #region Constants

    private const string DefaultEnvironment = "Production";

    internal const int MaxNameLength = 100;

    internal const int MinProcessTimeoutSeconds = WebSiteConstants.DefaultProcessTimeoutSeconds;

    /// <summary>
    /// Allowed as public ports although below <see cref="MinWebApplicationPort"/>.
    /// </summary>
    private static readonly int[] WellKnownWebPorts = [80, 443];

    /// <summary>
    /// Lower ports belong to system services.
    /// </summary>
    internal const int MinWebApplicationPort = 1024;

    internal const int MaxWebApplicationPort = 65535;

    internal const int EnvVarKeyMaxLength = 256;

    internal const int EnvVarValueMaxLength = 4096;

    /// <summary>
    /// The variables that override what the package sets on a site's process: its address, which detaches the site from
    /// its rule, and its environment, which has its own field. Measured on ASP.NET Core 10 under the package's two: the
    /// unprefixed and DOTNET_ names win over the ASPNETCORE_ ones, and configuration reads a name whatever its case.
    /// </summary>
    private static readonly string[] PackageSetVariables =
        [WebSiteConstants.AspNetCoreUrlsVariable, "URLS", "DOTNET_URLS", WebSiteConstants.AspNetCoreEnvironmentVariable, "DOTNET_ENVIRONMENT"];

    /// <summary>
    /// An endpoint in Kestrel's configuration replaces the address the package sets too, however its name is spelt
    /// (measured): "__" or ":" between levels, any case, with or without one of the prefixes configuration strips.
    /// </summary>
    private const string KestrelEndpointsSection = "Kestrel:Endpoints:";

    private const string ConfigurationLevelSeparator = ":";

    private const string EnvironmentLevelSeparator = "__";

    private static readonly string[] ConfigurationPrefixes = ["ASPNETCORE_", "DOTNET_"];

    /// <summary>
    /// Dot-separated alphanumeric labels; a hyphen is allowed except at a label's ends.
    /// </summary>
    private const string HostNamePattern = @"^[a-zA-Z0-9]([a-zA-Z0-9\-]*[a-zA-Z0-9])?(\.[a-zA-Z0-9]([a-zA-Z0-9\-]*[a-zA-Z0-9])?)*$";

    /// <summary>
    /// Reads the culture current when a rule runs, not when the type loaded: a culture switch applies.
    /// </summary>
    private static readonly Localizer Messages = new();

    #endregion

    #region General

    /// <summary>
    /// Guid.Empty until the configuration is persisted.
    /// </summary>
    public Guid Id { get; set; } = Guid.Empty;

    public string Name { get; set; } = "";

    #endregion

    #region Application

    /// <summary>
    /// The DSM account the site runs as, and its DSM task's name: assigned by the server, kept on every edit. Empty for a
    /// site saved before sites had one, until it is next started or edited.
    /// </summary>
    public string Account { get; set; } = "";

    public string ApplicationPath { get; set; } = "";

    public string ApplicationRealPath { get; set; } = "";

    /// <summary>
    /// 0 until the server assigns one from the package's range, when the site is added; kept on every edit.
    /// </summary>
    public int InternalPort { get; set; }

    public string Environment { get; set; } = DefaultEnvironment;

    public bool IsEnabled { get; set; } = true;

    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// Graceful shutdown timeout in seconds.
    /// </summary>
    public int ProcessTimeoutSeconds { get; set; } = WebSiteConstants.DefaultProcessTimeoutSeconds;

    public Dictionary<string, string> AdditionalEnvironmentVariables { get; set; } = [];

    #endregion

    #region Reverse Proxy

    public string HostName { get; set; } = "";

    public int PublicPort { get; set; } = WebSiteConstants.DefaultPublicPort;

    public ProtocolType Protocol { get; set; } = ProtocolType.HTTPS;

    public bool EnableHSTS { get; set; } = true;

    #endregion

    #region Copy

    /// <summary>
    /// A copy to edit, sharing nothing the edit could change. Fields are copied one by one, so a property added later is
    /// copied too; the dictionary is the only mutable member and gets its own.
    /// </summary>
    public WebSiteConfiguration Clone()
    {
        var copy = (WebSiteConfiguration)MemberwiseClone();
        copy.AdditionalEnvironmentVariables = new(AdditionalEnvironmentVariables);

        return copy;
    }

    #endregion

    #region Validation

    /// <summary>
    /// One refusal at most per field, each naming it: an empty name is not also of the wrong length.
    /// </summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (String.IsNullOrWhiteSpace(Name))
        {
            yield return Refusal(LK.WebSiteConfiguration.NameRequired, nameof(Name));
        }
        else if (Name.Length > MaxNameLength)
        {
            yield return Refusal(LK.WebSiteConfiguration.NameLength, nameof(Name));
        }

        if (String.IsNullOrWhiteSpace(ApplicationPath))
        {
            yield return Refusal(LK.WebSiteConfiguration.ApplicationPathRequired, nameof(ApplicationPath));
        }
        else if (!ApplicationPath.StartsWith('/'))
        {
            yield return Refusal(LK.WebSiteConfiguration.InvalidPath, nameof(ApplicationPath));
        }

        if (String.IsNullOrWhiteSpace(Environment))
        {
            yield return Refusal(LK.WebSiteConfiguration.EnvironmentRequired, nameof(Environment));
        }

        if (ProcessTimeoutSeconds is < MinProcessTimeoutSeconds or > WebSiteConstants.MaxProcessTimeoutSeconds)
        {
            yield return Refusal(LK.WebSiteConfiguration.ProcessTimeoutRange, nameof(ProcessTimeoutSeconds));
        }

        if (String.IsNullOrWhiteSpace(HostName))
        {
            yield return Refusal(LK.WebSiteConfiguration.HostNameRequired, nameof(HostName));
        }
        else if (!HostNameFormat().IsMatch(HostName))
        {
            yield return Refusal(LK.WebSiteConfiguration.InvalidHostName, nameof(HostName));
        }

        if (PublicPort <= 0)
        {
            yield return Refusal(LK.WebSiteConfiguration.PublicPortRequired, nameof(PublicPort));
        }
        else if (!WellKnownWebPorts.Contains(PublicPort) && PublicPort is < MinWebApplicationPort or > MaxWebApplicationPort)
        {
            yield return Refusal(LK.WebSiteConfiguration.PublicPortRange, nameof(PublicPort));
        }
        else if (PublicPort is >= WebSiteConstants.ReservedPortFirst and <= WebSiteConstants.ReservedPortLast)
        {
            // DSM refuses it anyway once the range is declared, with a code the user cannot act on
            yield return Refusal(LK.WebSiteConfiguration.PublicPortReserved, nameof(PublicPort));
        }

        // The first variable refused is named; the next ones wait until it is fixed
        foreach (var (name, value) in AdditionalEnvironmentVariables)
        {
            if (String.IsNullOrWhiteSpace(name))
            {
                yield return Refusal(LK.Validation.EnvVarKeyRequired, nameof(AdditionalEnvironmentVariables));
                break;
            }

            if (OverridesWhatThePackageSets(name))
            {
                yield return Refusal(LK.Validation.EnvVarSetByPackage, nameof(AdditionalEnvironmentVariables), name);
                break;
            }

            if (name.Length > EnvVarKeyMaxLength)
            {
                yield return Refusal(LK.Validation.EnvVarKeyTooLong, nameof(AdditionalEnvironmentVariables), name, EnvVarKeyMaxLength);
                break;
            }

            if (value?.Length > EnvVarValueMaxLength)
            {
                yield return Refusal(LK.Validation.EnvVarValueTooLong, nameof(AdditionalEnvironmentVariables), name, EnvVarValueMaxLength);
                break;
            }
        }
    }

    private static bool OverridesWhatThePackageSets(string name)
    {
        var prefix = ConfigurationPrefixes.FirstOrDefault(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var key = (prefix is null ? name : name[prefix.Length..]).Replace(EnvironmentLevelSeparator, ConfigurationLevelSeparator, StringComparison.Ordinal);

        return PackageSetVariables.Contains(name, StringComparer.OrdinalIgnoreCase) || key.StartsWith(KestrelEndpointsSection, StringComparison.OrdinalIgnoreCase);
    }

    private static ValidationResult Refusal(string resourceKey, string member, params object[] arguments)
        => new(Messages[resourceKey, arguments], [member]);

    [GeneratedRegex(HostNamePattern)]
    private static partial Regex HostNameFormat();

    #endregion
}
