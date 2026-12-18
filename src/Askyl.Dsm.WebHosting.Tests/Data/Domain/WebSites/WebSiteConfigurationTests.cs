using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Globalization.Validators;

namespace Askyl.Dsm.WebHosting.Tests.Data.Domain.WebSites;

public class WebSiteConfigurationTests
{
    // The validator writes this one as a literal, not a constant a test could read
    private const int NameMaxLength = 100;

    #region Clone

    [Fact]
    public void Clone_CopiesEveryValueAndSharesNothingMutable()
    {
        // The site dialog edits the clone: whatever it shares with the list's site, an abandoned edit would change
        var original = new WebSiteConfiguration
        {
            Id = Guid.NewGuid(),
            Name = "Site",
            HostName = "site.example",
            InternalPort = WebSiteConfigurationValidator.MinWebApplicationPort + 1,
            AdditionalEnvironmentVariables = { ["KEY"] = "value" }
        };

        var copy = original.Clone();

        foreach (var property in typeof(WebSiteConfiguration).GetProperties())
        {
            var value = property.GetValue(original);
            var copied = property.GetValue(copy);

            if (value is string or ValueType)
            {
                Assert.Equal(value, copied);
            }
            else
            {
                // A mutable member added later fails here until Clone gives the copy its own
                Assert.NotSame(value, copied);
            }
        }

        Assert.Equal(original.AdditionalEnvironmentVariables, copy.AdditionalEnvironmentVariables);
    }

    #endregion

    #region Validation

    [Fact]
    public void Validate_TheValidConfiguration_Passes()
    {
        Assert.True(new WebSiteConfigurationValidator().Validate(CreateValidConfig()).IsValid);
    }

    [Theory]
    [InlineData(nameof(WebSiteConfiguration.Name), "")]
    [InlineData(nameof(WebSiteConfiguration.Name), null)]
    [InlineData(nameof(WebSiteConfiguration.ApplicationPath), "")]
    [InlineData(nameof(WebSiteConfiguration.ApplicationPath), null)]
    [InlineData(nameof(WebSiteConfiguration.HostName), "")]
    [InlineData(nameof(WebSiteConfiguration.HostName), null)]
    [InlineData(nameof(WebSiteConfiguration.Environment), "")]
    [InlineData(nameof(WebSiteConfiguration.Environment), null)]
    public void Validate_ARequiredTextLeftEmpty_Fails(string property, string? value)
    {
        var config = CreateValidConfig();
        typeof(WebSiteConfiguration).GetProperty(property)!.SetValue(config, value);

        Assert.False(IsAccepted(config, property));
    }

    [Theory]
    [InlineData(NameMaxLength, true)]
    [InlineData(NameMaxLength + 1, false)]
    public void Validate_Name_IsAcceptedUpToItsMaximumLength(int length, bool accepted)
    {
        var config = CreateValidConfig();
        config.Name = new string('A', length);

        Assert.Equal(accepted, IsAccepted(config, nameof(WebSiteConfiguration.Name)));
    }

    [Theory]
    [InlineData(WebSiteConfigurationValidator.MinProcessTimeoutSeconds - 1, false)]
    [InlineData(WebSiteConstants.MaxProcessTimeoutSeconds + 1, false)]
    [InlineData(WebSiteConfigurationValidator.MinProcessTimeoutSeconds, true)]
    [InlineData(WebSiteConstants.MaxProcessTimeoutSeconds, true)]
    public void Validate_ProcessTimeoutSeconds_IsAcceptedWithinItsBounds(int seconds, bool accepted)
    {
        var config = CreateValidConfig();
        config.ProcessTimeoutSeconds = seconds;

        Assert.Equal(accepted, IsAccepted(config, nameof(WebSiteConfiguration.ProcessTimeoutSeconds)));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(80, true)]
    [InlineData(443, true)]
    [InlineData(1, false)]
    // Between the well-known ports and the first a web application may use
    [InlineData(500, false)]
    [InlineData(WebSiteConfigurationValidator.MinWebApplicationPort, true)]
    [InlineData(WebSiteConfigurationValidator.MaxWebApplicationPort, true)]
    [InlineData(WebSiteConfigurationValidator.MaxWebApplicationPort + 1, false)]
    // DSM refuses a rule listening on the package's declared range, with a code the user cannot act on
    [InlineData(WebSiteConstants.ReservedPortFirst, false)]
    [InlineData(WebSiteConstants.ReservedPortLast, false)]
    [InlineData(WebSiteConstants.ReservedPortFirst - 1, true)]
    [InlineData(WebSiteConstants.ReservedPortLast + 1, true)]
    public void Validate_PublicPort_IsAcceptedOnlyWhereARuleMayListen(int port, bool accepted)
    {
        var config = CreateValidConfig();
        config.PublicPort = port;

        Assert.Equal(accepted, IsAccepted(config, nameof(WebSiteConfiguration.PublicPort)));
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Whether the validator leaves <paramref name="property"/> without an error; refused implies an invalid configuration.
    /// </summary>
    private static bool IsAccepted(WebSiteConfiguration config, string property)
        => !new WebSiteConfigurationValidator().Validate(config).Errors.Any(e => e.PropertyName == property);

    private static WebSiteConfiguration CreateValidConfig()
    {
        return new()
        {
            Name = "TestSite",
            ApplicationPath = "/path/to/app.dll",
            InternalPort = 5000,
            PublicPort = 443,
            HostName = "example.com",
            Environment = "Production",
            ProcessTimeoutSeconds = 30
        };
    }

    #endregion
}
