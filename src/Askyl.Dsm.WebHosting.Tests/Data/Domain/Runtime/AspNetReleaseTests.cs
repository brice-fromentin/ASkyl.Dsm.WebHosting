using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Tests.Data.Domain.Runtime;

public class AspNetReleaseTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Create_CopiesTheReleaseAndTakesTheInstalledState(bool isInstalled)
    {
        var releaseDate = DateTimeOffset.UtcNow;
        var releaseInfo = new AspNetCoreReleaseInfo("8.0.1", "8.0", releaseDate, isSecurity: true, isLts: true, AspNetCoreReleaseType.LTS);

        var release = AspNetRelease.Create(releaseInfo, isInstalled);

        Assert.Equal("8.0.1", release.Version);
        Assert.True(release.IsSecurity);
        Assert.Equal(releaseDate, release.ReleaseDate);
        Assert.Equal(isInstalled, release.IsInstalled);
    }
}
