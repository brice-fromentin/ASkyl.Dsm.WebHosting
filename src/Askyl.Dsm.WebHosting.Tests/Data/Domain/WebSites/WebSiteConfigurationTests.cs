using System.ComponentModel.DataAnnotations;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Globalization;

namespace Askyl.Dsm.WebHosting.Tests.Data.Domain.WebSites;

public class WebSiteConfigurationTests
{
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
            InternalPort = WebSiteConfiguration.MinWebApplicationPort + 1,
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
        var config = CreateValidConfig();

        Assert.True(Validator.TryValidateObject(config, new(config), null));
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
    [InlineData(nameof(WebSiteConfiguration.Name), "", LK.WebSiteConfiguration.NameRequired)]
    [InlineData(nameof(WebSiteConfiguration.ApplicationPath), "", LK.WebSiteConfiguration.ApplicationPathRequired)]
    [InlineData(nameof(WebSiteConfiguration.HostName), "", LK.WebSiteConfiguration.HostNameRequired)]
    [InlineData(nameof(WebSiteConfiguration.PublicPort), 0, LK.WebSiteConfiguration.PublicPortRequired)]
    public void Validate_AValueBreakingSeveralRules_GetsTheFirstRefusalOnly(string property, object value, string resourceKey)
    {
        // One message per field: an empty value is not also of the wrong form, a port of 0 not also out of range
        var config = CreateValidConfig();
        typeof(WebSiteConfiguration).GetProperty(property)!.SetValue(config, value);

        var refusal = Assert.Single(config.Validate(new(config)));

        Assert.Equal([property], refusal.MemberNames);
        Assert.Equal(new Localizer()[resourceKey], refusal.ErrorMessage);
    }

    [Theory]
    [InlineData(WebSiteConfiguration.MaxNameLength, true)]
    [InlineData(WebSiteConfiguration.MaxNameLength + 1, false)]
    public void Validate_Name_IsAcceptedUpToItsMaximumLength(int length, bool accepted)
    {
        var config = CreateValidConfig();
        config.Name = new string('A', length);

        Assert.Equal(accepted, IsAccepted(config, nameof(WebSiteConfiguration.Name)));
    }

    [Theory]
    [InlineData(WebSiteConfiguration.MinProcessTimeoutSeconds - 1, false)]
    [InlineData(WebSiteConstants.MaxProcessTimeoutSeconds + 1, false)]
    [InlineData(WebSiteConfiguration.MinProcessTimeoutSeconds, true)]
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
    [InlineData(WebSiteConfiguration.MinWebApplicationPort, true)]
    [InlineData(WebSiteConfiguration.MaxWebApplicationPort, true)]
    [InlineData(WebSiteConfiguration.MaxWebApplicationPort + 1, false)]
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

    [Theory]
    [InlineData(0, 1, LK.Validation.EnvVarKeyRequired, 0)]
    [InlineData(WebSiteConfiguration.EnvVarKeyMaxLength + 1, 1, LK.Validation.EnvVarKeyTooLong, WebSiteConfiguration.EnvVarKeyMaxLength)]
    [InlineData(1, WebSiteConfiguration.EnvVarValueMaxLength + 1, LK.Validation.EnvVarValueTooLong, WebSiteConfiguration.EnvVarValueMaxLength)]
    public void Validate_AnEnvironmentVariableOutOfBounds_IsRefusedUnderItsField(int nameLength, int valueLength, string resourceKey, int limit)
    {
        // Under the field the site dialog edits them in, naming the variable at fault
        var config = CreateValidConfig();
        var name = new string('A', nameLength);
        config.AdditionalEnvironmentVariables = new() { ["FIRST"] = "fine", [name] = new string('B', valueLength) };

        var refusal = Assert.Single(config.Validate(new(config)));

        Assert.Equal([nameof(WebSiteConfiguration.AdditionalEnvironmentVariables)], refusal.MemberNames);
        Assert.Equal(new Localizer()[resourceKey, name, limit], refusal.ErrorMessage);
    }

    [Theory]
    [InlineData("ASPNETCORE_URLS")]
    [InlineData("URLS")]
    // .NET's configuration reads a name whatever its case
    [InlineData("urls")]
    [InlineData("DOTNET_URLS")]
    [InlineData("ASPNETCORE_ENVIRONMENT")]
    [InlineData("DOTNET_ENVIRONMENT")]
    // An endpoint in Kestrel's configuration, however the name is spelt: "__" or ":", any case, with either prefix
    [InlineData("Kestrel__Endpoints__Http__Url")]
    [InlineData("kestrel__endpoints__http__url")]
    [InlineData("Kestrel:Endpoints:Http:Url")]
    [InlineData("Kestrel__Endpoints:Http__Url")]
    [InlineData("ASPNETCORE_Kestrel__Endpoints__Http__Url")]
    [InlineData("dotnet_Kestrel:Endpoints:Http:Url")]
    public void Validate_AVariableOverridingWhatThePackageSets_IsRefusedUnderItsField(string name)
    {
        // Each replaced the port the site's rule forwards to, or the Environment field, without a word (measured on ASP.NET
        // Core 10, under the package's ASPNETCORE_URLS and ASPNETCORE_ENVIRONMENT)
        var config = CreateValidConfig();
        config.AdditionalEnvironmentVariables = new() { ["FIRST"] = "fine", [name] = "value" };

        var refusal = Assert.Single(config.Validate(new(config)));

        Assert.Equal([nameof(WebSiteConfiguration.AdditionalEnvironmentVariables)], refusal.MemberNames);
        Assert.Equal(new Localizer()[LK.Validation.EnvVarSetByPackage, name], refusal.ErrorMessage);
    }

    [Theory]
    // ASP.NET Core reads them, but ignores them while the package's ASPNETCORE_URLS is set (measured)
    [InlineData("ASPNETCORE_HTTP_PORTS")]
    [InlineData("HTTPS_PORTS")]
    // Not read as the environment's name (measured)
    [InlineData("ENVIRONMENT")]
    // Kestrel's settings that are not an endpoint leave the address alone (measured)
    [InlineData("Kestrel__EndpointDefaults__Protocols")]
    [InlineData("Kestrel__Endpoints")]
    public void Validate_AVariableThePackagesOwnOverride_IsAccepted(string name)
    {
        var config = CreateValidConfig();
        config.AdditionalEnvironmentVariables = new() { [name] = "value" };

        Assert.Empty(config.Validate(new(config)));
    }

    [Fact]
    public void Validate_EnvironmentVariablesAtTheirLimits_AreAccepted()
    {
        var config = CreateValidConfig();
        config.AdditionalEnvironmentVariables = new()
        {
            [new string('A', WebSiteConfiguration.EnvVarKeyMaxLength)] = new string('B', WebSiteConfiguration.EnvVarValueMaxLength),
            ["EMPTY"] = String.Empty
        };

        Assert.Empty(config.Validate(new(config)));
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Whether the rules leave <paramref name="property"/> without a refusal; refused implies an invalid configuration.
    /// </summary>
    private static bool IsAccepted(WebSiteConfiguration config, string property)
        => !config.Validate(new(config)).Any(refusal => refusal.MemberNames.Contains(property));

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
