using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Globalization;

public class GlobalizationSettingsTests
{
    private static GlobalizationSettings CreateSettings()
    {
        var loggerMock = new Mock<ILogger<ILogGlobalizationSettings>>();
        return new(loggerMock.Object);
    }

    #region Supported Cultures

    [Theory]
    [InlineData("en-US")]
    [InlineData("fr-FR")]
    public void SupportedCultures_ContainsExpectedCulture(string cultureName)
    {
        // Arrange
        var settings = CreateSettings();

        // Assert
        Assert.Contains(settings.SupportedCultures, c => c.Name == cultureName);
    }

    [Fact]
    public void SupportedCultures_NoDuplicates()
    {
        // Arrange
        var settings = CreateSettings();
        var names = settings.SupportedCultures.Select(c => c.Name).ToList();

        // Assert
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    #endregion

    #region SystemCulture

    [Fact]
    public void SystemCulture_IsNullByDefault()
    {
        // Arrange
        var settings = CreateSettings();

        // Assert
        Assert.Null(settings.SystemCulture);
    }

    [Fact]
    public void SystemCulture_IsSettable()
    {
        // Arrange
        var settings = CreateSettings();

        // Act
        settings.SystemCulture = "fr-FR";

        // Assert
        Assert.Equal("fr-FR", settings.SystemCulture);
    }

    #endregion
}
