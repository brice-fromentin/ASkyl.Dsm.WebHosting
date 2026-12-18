using Askyl.Dsm.WebHosting.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Tests.Data.Domain.Runtime;

public class AspNetCoreReleaseInfoTests
{
    #region Constructor Null Guards

    [Fact]
    public void Constructor_NullVersion_ThrowsArgumentNullException()
    {
        // Arrange & Act
        var act = () => new AspNetCoreReleaseInfo(null!, "8.0");

        // Assert
        var ex = Assert.Throws<ArgumentNullException>(act);
        Assert.Equal("version", ex.ParamName);
    }

    [Fact]
    public void Constructor_NullProductVersion_ThrowsArgumentNullException()
    {
        // Arrange & Act
        var act = () => new AspNetCoreReleaseInfo("8.0.1", null!);

        // Assert
        var ex = Assert.Throws<ArgumentNullException>(act);
        Assert.Equal("productVersion", ex.ParamName);
    }

    #endregion

    #region CreateChannel

    [Fact]
    public void CreateChannel_SetsEmptyVersion()
    {
        // Act
        var info = AspNetCoreReleaseInfo.CreateChannel("8.0", isLts: true, AspNetCoreReleaseType.LTS);

        // Assert
        Assert.Equal("", info.Version);
    }

    [Fact]
    public void CreateChannel_SetsProductVersion()
    {
        // Act
        var info = AspNetCoreReleaseInfo.CreateChannel("8.0", isLts: true, AspNetCoreReleaseType.LTS);

        // Assert
        Assert.Equal("8.0", info.ProductVersion);
    }

    [Fact]
    public void CreateChannel_SetsIsLts()
    {
        // Act
        var info = AspNetCoreReleaseInfo.CreateChannel("8.0", isLts: true, AspNetCoreReleaseType.LTS);

        // Assert
        Assert.True(info.IsLts);
    }

    [Fact]
    public void CreateChannel_SetsNonLts()
    {
        // Act
        var info = AspNetCoreReleaseInfo.CreateChannel("9.0", isLts: false, AspNetCoreReleaseType.STS);

        // Assert
        Assert.False(info.IsLts);
        Assert.Equal(AspNetCoreReleaseType.STS, info.ReleaseType);
    }

    [Fact]
    public void CreateChannel_NullsReleaseDateAndSecurity()
    {
        // Act
        var info = AspNetCoreReleaseInfo.CreateChannel("8.0", isLts: true, AspNetCoreReleaseType.LTS);

        // Assert
        Assert.Null(info.ReleaseDate);
        Assert.False(info.IsSecurity);
    }

    #endregion
}
