using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Tests.Data.Domain.Runtime;

public class AspNetCoreReleaseInfoTests
{
    [Theory]
    [InlineData(null, "8.0", "version")]
    [InlineData("8.0.1", null, "productVersion")]
    public void Constructor_WithoutAVersion_Throws(string? version, string? productVersion, string parameter)
    {
        var exception = Assert.Throws<ArgumentNullException>(() => new AspNetCoreReleaseInfo(version!, productVersion!));

        Assert.Equal(parameter, exception.ParamName);
    }

    [Theory]
    [InlineData("8.0", true, AspNetCoreReleaseType.LTS)]
    [InlineData("9.0", false, AspNetCoreReleaseType.STS)]
    public void CreateChannel_KeepsTheChannelAndNoRelease(string productVersion, bool isLts, AspNetCoreReleaseType releaseType)
    {
        var info = AspNetCoreReleaseInfo.CreateChannel(productVersion, isLts, releaseType);

        Assert.Equal("", info.Version);
        Assert.Equal(productVersion, info.ProductVersion);
        Assert.Equal(isLts, info.IsLts);
        Assert.Equal(releaseType, info.ReleaseType);
        Assert.Null(info.ReleaseDate);
        Assert.False(info.IsSecurity);
    }
}
