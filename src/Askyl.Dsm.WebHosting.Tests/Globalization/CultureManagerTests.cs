using System.Globalization;
using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Client.Extensions;
using Askyl.Dsm.WebHosting.Ui.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;
using Moq.Protected;

namespace Askyl.Dsm.WebHosting.Tests.Globalization;

public class CultureManagerTests
{
    #region Setup

    private Mock<IJSRuntime> CreateJsRuntimeMock()
    {
        return new Mock<IJSRuntime>();
    }

    private Mock<ILogger<ILogCultureManager>> CreateLoggerMock()
    {
        return new Mock<ILogger<ILogCultureManager>>();
    }

    #endregion

    #region Interop Failure

    [Fact]
    public void ApplyCulture_WhenInteropFailsUnexpectedly_SwallowsItAndKeepsTheCulture()
    {
        // Writing lang and dir is cosmetic: any interop failure, not only JSException, must not fault the application
        var jsRuntime = CreateJsRuntimeMock();
        var recorder = new CapturingLogger<ILogCultureManager>();

        jsRuntime.Setup(j => j.InvokeAsync<IJSVoidResult>(It.IsAny<string>(), It.IsAny<object?[]?>()))
                 .Throws(new InvalidOperationException("JavaScript interop calls cannot be issued at this time"));

        var cultureManager = new CultureManager(jsRuntime.Object, recorder);

        // Act
        cultureManager.InitializeFromLogin("en-US", null, null);

        // Assert — the culture still applied, and the failure was logged
        Assert.Equal("en-US", cultureManager.CurrentCulture.Name);
        Assert.Contains(recorder.Messages, m => m.Contains("html lang and dir", StringComparison.Ordinal));
    }

    #endregion

    #region Wiring

    [Theory]
    [InlineData(ApplicationConstants.HttpClientName)]
    [InlineData(ApplicationConstants.SiteOperationHttpClientName)]
    public async Task TheCultureLoginApplied_SurvivesTheNextRequest_AndTravelsWithIt(string clientName)
    {
        // Seen in a browser: labels went back to the system language at the next click. IHttpClientFactory builds each
        // handler in a scope of its own, so a scoped culture manager was a second one, built for the request: it
        // reapplied the system culture to the process defaults, which later events run under, and sent it as
        // Accept-Language. The account's own date format tells the login's culture apart whatever the system's is.
        const string accountDateFormat = "yyyy-MM-dd";
        string? acceptLanguage = null;
        var primary = new Mock<HttpMessageHandler>();
        primary.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback((HttpRequestMessage request, CancellationToken _) => acceptLanguage = request.Headers.AcceptLanguage.ToString())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(CreateJsRuntimeMock().Object);
        services.AddCultureAwareHttpClients(new Uri("https://localhost/adwh/"));
        services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => primary.Object));

        await using var provider = services.BuildServiceProvider();
        // Blazor WebAssembly resolves the components' services from one scope for the application's lifetime
        await using var application = provider.CreateAsyncScope();
        application.ServiceProvider.GetRequiredService<ICultureManager>().InitializeFromLogin("en-US", accountDateFormat, null);

        await application.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName).GetAsync("api/v1/anything");

        Assert.Equal(accountDateFormat, CultureInfo.DefaultThreadCurrentCulture?.DateTimeFormat.ShortDatePattern);
        Assert.Equal("en-US", acceptLanguage);
    }

    #endregion

    #region InitializeFromLogin

    // Without the environment variable SupportedCultures is just en-US: any other culture falls back to the
    // system's, so it would pass only on a host whose ambient culture matches.
    [Theory]
    [InlineData("en-US")]
    public void InitializeFromLogin_ValidCulture_AppliesAndSyncsCulture(string cultureName)
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);

        // Act
        cultureManager.InitializeFromLogin(cultureName, null, null);

        // Assert
        Assert.Equal(cultureName, cultureManager.CurrentCulture.Name);
        Assert.Equal(cultureName, cultureManager.CurrentUICulture.Name);
        Assert.Same(cultureManager.CurrentCulture, cultureManager.CurrentUICulture);
    }

    [Fact]
    public void InitializeFromLogin_ValidButUnsupportedCulture_FallsBackToSystemResolution()
    {
        // Arrange — a fresh manager reflects system resolution, an expectation independent of the host's culture
        var expected = new CultureManager(CreateJsRuntimeMock().Object, CreateLoggerMock().Object).CurrentCulture.Name;
        var cultureManager = new CultureManager(CreateJsRuntimeMock().Object, CreateLoggerMock().Object);

        // Act — fr-FR is a real culture but is absent from SupportedCultures
        cultureManager.InitializeFromLogin("fr-FR", null, null);

        // Assert
        Assert.Equal(expected, cultureManager.CurrentCulture.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("xx-XX")]
    public void InitializeFromLogin_InvalidInput_FallsBackGracefully(string? cultureName)
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);

        // Act
        cultureManager.InitializeFromLogin(cultureName, null, null);

        // Assert - should fall back to a valid culture, not throw
        Assert.NotNull(cultureManager.CurrentCulture);
    }

    #endregion

    #region InitializeFromLogin with Date/Time Formats

    [Theory]
    [InlineData("yyyy/MM/dd", null, "yyyy/MM/dd", null)]
    [InlineData(null, "H:mm", null, "H:mm")]
    [InlineData("dd/MM/yyyy", "HH:mm:ss", "dd/MM/yyyy", "HH:mm:ss")]
    public void InitializeFromLogin_ApplyFormats(string? dateFormat, string? timeFormat, string? expectedDatePattern, string? expectedTimePattern)
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);

        // Act
        cultureManager.InitializeFromLogin("en-US", dateFormat, timeFormat);

        // Assert
        if (expectedDatePattern != null)
        {
            Assert.Equal(expectedDatePattern, cultureManager.CurrentCulture.DateTimeFormat.ShortDatePattern);
        }

        if (expectedTimePattern != null)
        {
            Assert.Equal(expectedTimePattern, cultureManager.CurrentCulture.DateTimeFormat.ShortTimePattern);
        }
    }

    [Fact]
    public void InitializeFromLogin_NullFormats_UsesCultureDefaults()
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);

        // Act
        cultureManager.InitializeFromLogin("en-US", null, null);

        // Assert — patterns are non-empty culture defaults, not null
        Assert.NotEmpty(cultureManager.CurrentCulture.DateTimeFormat.ShortDatePattern);
        Assert.NotEmpty(cultureManager.CurrentCulture.DateTimeFormat.ShortTimePattern);
    }

    #endregion

    #region ResetToSystem

    [Fact]
    public void ResetToSystem_ResetsToValidCulture()
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);
        cultureManager.InitializeFromLogin("fr-FR", null, null);

        // Act
        cultureManager.ResetToSystem();

        // Assert — resets without throwing and returns to a valid culture
        Assert.NotNull(cultureManager.CurrentCulture);
    }

    #endregion

    #region Culture Cloning (Isolation)

    [Fact]
    public void InitializeFromLogin_WithDateFormat_DoesNotModifySharedCultureInfo()
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);
        var originalCulture = new CultureInfo("en-US");
        var originalShortDatePattern = originalCulture.DateTimeFormat.ShortDatePattern;

        // Act
        cultureManager.InitializeFromLogin("en-US", "dd/MM/yyyy", null);

        // Assert - the shared CultureInfo should not be modified
        Assert.Equal(originalShortDatePattern, originalCulture.DateTimeFormat.ShortDatePattern);
    }

    #endregion

    #region Null/Empty/Invalid Format Handling

    [Theory]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, "")]
    [InlineData(null, "   ")]
    public void InitializeFromLogin_NullOrWhitespaceFormat_KeepsCultureDefault(string? dateFormat, string? timeFormat)
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);
        var originalCulture = new CultureInfo("en-US");

        // Act — null/whitespace is treated as absent by IsNullOrWhiteSpace guard
        cultureManager.InitializeFromLogin("en-US", dateFormat, timeFormat);

        // Assert — format is ignored, culture keeps its default pattern
        Assert.Equal(originalCulture.DateTimeFormat.ShortDatePattern, cultureManager.CurrentCulture.DateTimeFormat.ShortDatePattern);
        Assert.Equal(originalCulture.DateTimeFormat.ShortTimePattern, cultureManager.CurrentCulture.DateTimeFormat.ShortTimePattern);
    }

    [Theory]
    [InlineData("@@@")]
    [InlineData("xx-YY")]
    [InlineData("H:mm:zz")]
    [InlineData("invalid-format-string")]
    public void InitializeFromLogin_ArbitraryDateFormat_HandlesGracefully(string dateFormat)
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);

        // Act — arbitrary format strings should not throw (ShortDatePattern accepts almost any string)
        cultureManager.InitializeFromLogin("en-US", dateFormat, null);

        // Assert — method completes without throwing, format is applied (or kept as default if rejected)
        Assert.NotNull(cultureManager.CurrentCulture);
    }

    [Theory]
    [InlineData("@@@")]
    [InlineData("xx-YY")]
    [InlineData("H:mm:zz")]
    [InlineData("invalid-format-string")]
    public void InitializeFromLogin_ArbitraryTimeFormat_HandlesGracefully(string timeFormat)
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);

        // Act — arbitrary format strings should not throw
        cultureManager.InitializeFromLogin("en-US", null, timeFormat);

        // Assert — method completes without throwing
        Assert.NotNull(cultureManager.CurrentCulture);
    }

    #endregion

    #region CurrentCulture Property

    [Fact]
    public void CurrentCulture_ReturnsValidCulture()
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);

        // Act & Assert
        Assert.NotNull(cultureManager.CurrentCulture);
    }

    [Fact]
    public void CurrentUICulture_EqualsCurrentCulture()
    {
        // Arrange
        var jsRuntime = CreateJsRuntimeMock();
        var logger = CreateLoggerMock();
        var cultureManager = new CultureManager(jsRuntime.Object, logger.Object);

        // Act & Assert
        Assert.Same(cultureManager.CurrentCulture, cultureManager.CurrentUICulture);
    }

    #endregion

    #region Safe Static Initialization (Fallback Paths)

    [Fact]
    public void StaticInitialization_AllFallbacks_ConvergeOnExpectedValues()
    {
        // Act — force static initialization
        _ = new CultureManager(CreateJsRuntimeMock().Object, CreateLoggerMock().Object);

        // Assert — supported cultures defaults to en-US when environment variable is not set
        Assert.Single(CultureManager.SupportedCultures);
        Assert.Equal("en-US", CultureManager.SupportedCultures[0].Name);

        // Assert — a browser culture is always resolved, its value host-dependent; system is null (no environment variable)
        Assert.NotNull(CultureManager.BrowserCulture);
        Assert.Null(CultureManager.SystemCulture);
        Assert.NotEmpty(CultureManager.SupportedCultures);
    }

    #endregion
}
