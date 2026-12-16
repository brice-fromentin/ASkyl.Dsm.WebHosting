using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using FluentValidation;

namespace Askyl.Dsm.WebHosting.Globalization.Validators;

public sealed class WebSiteConfigurationValidator : AbstractValidator<WebSiteConfiguration>
{
    public WebSiteConfigurationValidator()
    {
        // One message per field: an empty name is not also of the wrong length
        RuleLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.Name)
            .NotEmpty().WithLocalizedMessage(LK.WebSiteConfiguration.NameRequired)
            .Length(1, 100).WithLocalizedMessage(LK.WebSiteConfiguration.NameLength);

        RuleFor(x => x.ApplicationPath)
            .NotEmpty().WithLocalizedMessage(LK.WebSiteConfiguration.ApplicationPathRequired)
            .Must(path => path != null && path.StartsWith("/")).WithLocalizedMessage(LK.WebSiteConfiguration.InvalidPath);

        RuleFor(x => x.Environment)
            .NotEmpty().WithLocalizedMessage(LK.WebSiteConfiguration.EnvironmentRequired);

        RuleFor(x => x.ProcessTimeoutSeconds)
            .InclusiveBetween(WebSiteConstants.MinProcessTimeoutSeconds, WebSiteConstants.MaxProcessTimeoutSeconds)
            .WithLocalizedMessage(LK.WebSiteConfiguration.ProcessTimeoutRange);

        RuleFor(x => x.HostName)
            .NotEmpty().WithLocalizedMessage(LK.WebSiteConfiguration.HostNameRequired)
            .Matches(WebSiteConstants.HostNamePattern).WithLocalizedMessage(LK.WebSiteConfiguration.InvalidHostName);

        RuleFor(x => x.PublicPort)
            .GreaterThan(0).WithLocalizedMessage(LK.WebSiteConfiguration.PublicPortRequired)
            .Must(port => WebSiteConstants.WellKnownWebPorts.Contains(port) || port is >= WebSiteConstants.MinWebApplicationPort and <= WebSiteConstants.MaxWebApplicationPort)
            .WithLocalizedMessage(LK.WebSiteConfiguration.PublicPortRange)
            // DSM refuses it anyway once the range is declared, with a code the user cannot act on
            .Must(port => port is < WebSiteConstants.ReservedPortFirst or > WebSiteConstants.ReservedPortLast)
            .WithLocalizedMessage(LK.WebSiteConfiguration.PublicPortReserved);
    }
}
