using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Tools.Extensions;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Extensions;

public class ExtensionMethodsTests
{
    #region ApiResponseExtensions

    [Fact]
    public void IsValid_ResponseNull_ReturnsFalse()
    {
        // Arrange
        ApiResponseBase<object>? response = null;

        // Act & Assert
        Assert.False(response.IsValid());
    }

    [Fact]
    public void IsValid_SuccessTrue_NoData_ReturnsTrue()
    {
        // Arrange
        var response = new ApiResponseBase<object> { Success = true };

        // Act & Assert
        Assert.True(response.IsValid());
    }

    [Fact]
    public void IsValid_SuccessFalse_ReturnsFalse()
    {
        // Arrange
        var response = new ApiResponseBase<object> { Success = false };

        // Act & Assert
        Assert.False(response.IsValid());
    }

    [Fact]
    public void IsValid_WithHasDataTrue_NullData_ReturnsFalse()
    {
        // Arrange
        var response = new ApiResponseBase<object> { Success = true, Data = null };

        // Act & Assert
        Assert.False(response.IsValid(hasData: true));
    }

    [Fact]
    public void IsValid_WithHasDataTrue_WithData_ReturnsTrue()
    {
        // Arrange
        var response = new ApiResponseBase<object> { Success = true, Data = new object() };

        // Act & Assert
        Assert.True(response.IsValid(hasData: true));
    }

    #endregion
}
