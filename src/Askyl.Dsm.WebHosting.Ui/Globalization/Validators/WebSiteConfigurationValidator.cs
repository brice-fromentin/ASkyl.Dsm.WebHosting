using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using FluentValidation;

namespace Askyl.Dsm.WebHosting.Globalization.Validators;

public sealed class WebSiteConfigurationValidator : AbstractValidator<WebSiteConfiguration>
{
    #region Constants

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

    /// <summary>
    /// Dot-separated alphanumeric labels; a hyphen is allowed except at a label's ends.
    /// </summary>
    private const string HostNamePattern = @"^[a-zA-Z0-9]([a-zA-Z0-9\-]*[a-zA-Z0-9])?(\.[a-zA-Z0-9]([a-zA-Z0-9\-]*[a-zA-Z0-9])?)*$";

    #endregion

    public WebSiteConfigurationValidator()
    {
        // One message per field: an empty name is not also of the wrong length
        RuleLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.Name)
            .NotEmpty().WithLocalizedMessage(LK.WebSiteConfiguration.NameRequired)
            .Length(1, MaxNameLength).WithLocalizedMessage(LK.WebSiteConfiguration.NameLength);

        RuleFor(x => x.ApplicationPath)
            .NotEmpty().WithLocalizedMessage(LK.WebSiteConfiguration.ApplicationPathRequired)
            .Must(path => path != null && path.StartsWith("/")).WithLocalizedMessage(LK.WebSiteConfiguration.InvalidPath);

        RuleFor(x => x.Environment)
            .NotEmpty().WithLocalizedMessage(LK.WebSiteConfiguration.EnvironmentRequired);

        RuleFor(x => x.ProcessTimeoutSeconds)
            .InclusiveBetween(MinProcessTimeoutSeconds, WebSiteConstants.MaxProcessTimeoutSeconds)
            .WithLocalizedMessage(LK.WebSiteConfiguration.ProcessTimeoutRange);

        RuleFor(x => x.HostName)
            .NotEmpty().WithLocalizedMessage(LK.WebSiteConfiguration.HostNameRequired)
            .Matches(HostNamePattern).WithLocalizedMessage(LK.WebSiteConfiguration.InvalidHostName);

        RuleFor(x => x.PublicPort)
            .GreaterThan(0).WithLocalizedMessage(LK.WebSiteConfiguration.PublicPortRequired)
            .Must(port => WellKnownWebPorts.Contains(port) || port is >= MinWebApplicationPort and <= MaxWebApplicationPort)
            .WithLocalizedMessage(LK.WebSiteConfiguration.PublicPortRange)
            // DSM refuses it anyway once the range is declared, with a code the user cannot act on
            .Must(port => port is < WebSiteConstants.ReservedPortFirst or > WebSiteConstants.ReservedPortLast)
            .WithLocalizedMessage(LK.WebSiteConfiguration.PublicPortReserved);
    }
}
