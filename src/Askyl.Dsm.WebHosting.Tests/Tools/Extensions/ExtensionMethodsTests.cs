using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Tools.Extensions;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Extensions;

public class ExtensionMethodsTests
{
    #region ApiResponseExtensions

    [Theory]
    [InlineData(null, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    public void IsValid_NeedsASuccessfulResponse_AndItsDataWhenAsked(bool? success, bool hasData, bool withData, bool expected)
    {
        // No success flag stands for no response at all
        var response = success is { } succeeded ? new ApiResponseBase<object> { Success = succeeded, Data = withData ? new object() : null } : null;

        Assert.Equal(expected, response.IsValid(hasData));
    }

    #endregion
}
