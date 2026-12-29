using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Globalization;

namespace Askyl.Dsm.WebHosting.Tests.Globalization;

/// <summary>
/// The rules' messages are resource keys worded when a rule runs, in the culture current then.
/// </summary>
public class ValidationMessageTests
{
    [Fact]
    public void Validate_WordsItsMessageInTheCurrentCulture()
    {
        var originalCulture = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            var config = new WebSiteConfiguration { Name = String.Empty };

            var refusal = NameRefusal(config);

            Assert.NotNull(refusal);
            Assert.NotEqual(LK.WebSiteConfiguration.NameRequired, refusal.ErrorMessage); // Not the key name
            Assert.Contains("name", refusal.ErrorMessage!.ToLowerInvariant());
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    [Fact]
    public void Validate_FollowsACultureSwitchedAfterAnEarlierValidation()
    {
        var originalCulture = CultureInfo.CurrentUICulture;

        try
        {
            // Run once under en-US, so anything the rules keep is in place before the switch
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            var config = new WebSiteConfiguration { Name = String.Empty };
            _ = NameRefusal(config);

            CultureInfo.CurrentUICulture = new CultureInfo("fr-FR");
            var refusal = NameRefusal(config);

            Assert.NotNull(refusal);
            var expectedFrench = Localizer.SharedResource.GetString(LK.WebSiteConfiguration.NameRequired, new CultureInfo("fr-FR"));
            Assert.Equal(expectedFrench, refusal.ErrorMessage);
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    [Fact]
    public void Validate_ResolvesTheRulesResource()
    {
        var originalCulture = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            var config = new WebSiteConfiguration
            {
                Name = "TestSite",
                ApplicationPath = "/path/to/app.dll",
                HostName = "example.com",
                Environment = "Production",
                ProcessTimeoutSeconds = 30,
                PublicPort = WebSiteConstants.ReservedPortFirst // Inside the package's range to trigger that refusal
            };

            var refusal = config.Validate(new(config)).Single();

            Assert.Equal([nameof(WebSiteConfiguration.PublicPort)], refusal.MemberNames);
            var expected = Localizer.SharedResource.GetString(LK.WebSiteConfiguration.PublicPortReserved, new CultureInfo("en-US"));
            Assert.Equal(expected, refusal.ErrorMessage);
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalCulture;
        }
    }

    #region Helpers

    static ValidationResult? NameRefusal(WebSiteConfiguration config)
        => config.Validate(new(config)).FirstOrDefault(refusal => refusal.MemberNames.Contains(nameof(WebSiteConfiguration.Name)));

    #endregion
}
