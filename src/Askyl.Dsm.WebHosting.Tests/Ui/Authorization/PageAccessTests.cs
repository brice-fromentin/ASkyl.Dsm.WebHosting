using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Authorization;

public class PageAccessTests
{
    [Theory]
    [InlineData("login")]
    [InlineData("LOGIN")]
    [InlineData("login/")]
    [InlineData("login?x=1")]
    [InlineData("login#a")]
    public void IsPublic_TheLoginPage_InAnySpelling(string path) => Assert.True(PageAccess.IsPublic(path));

    [Theory]
    [InlineData("")]
    [InlineData("loginx")]
    [InlineData("login/x")]
    [InlineData("login/../x")]
    [InlineData("notfound")]
    [InlineData(ApplicationConstants.LogArchiveRoute)]
    public void IsPublic_AnyOtherPage_IsProtected(string path) => Assert.False(PageAccess.IsPublic(path));
}
