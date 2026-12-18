using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Tests.Data.Results;

public class ResultTypesTests
{
    #region ApiResult

    [Fact]
    public void ApiResult_CreateSuccess_SetsSuccessAndNoError()
    {
        // Act
        var result = ApiResult.CreateSuccess("Done");

        // Assert
        Assert.True(result.Success);
        Assert.Equal("Done", result.Message);
        Assert.Equal(ApiErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void ApiResult_CreateSuccess_WithoutMessage_NullMessage()
    {
        // Act
        var result = ApiResult.CreateSuccess();

        // Assert
        Assert.True(result.Success);
        Assert.Null(result.Message);
        Assert.Equal(ApiErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void ApiResult_CreateFailure_WithMessage_SetsFailureAndDefaultCode()
    {
        // Act
        var result = ApiResult.CreateFailure("Oops");

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Oops", result.Message);
        Assert.Equal(ApiErrorCode.Failure, result.ErrorCode);
    }

    [Fact]
    public void ApiResult_CreateFailure_KeepsTheGivenCode()
    {
        // Act
        var result = ApiResult.CreateFailure(null, ApiErrorCode.Forbidden);

        // Assert
        Assert.False(result.Success);
        Assert.Null(result.Message);
        Assert.Equal(ApiErrorCode.Forbidden, result.ErrorCode);
    }

    #endregion

    #region ApiResult<T>

    [Fact]
    public void ApiResultOfT_CreateSuccess_SetsValueAndSuccess()
    {
        // Arrange
        List<string> items = ["first"];

        // Act
        var result = ApiResult<List<string>>.CreateSuccess(items, "OK");

        // Assert
        Assert.True(result.Success);
        Assert.Same(items, result.Value);
        Assert.Equal("OK", result.Message);
        Assert.Equal(ApiErrorCode.None, result.ErrorCode);
    }

    [Fact]
    public void ApiResultOfT_CreateFailure_LeavesNoValue()
    {
        // Act
        var result = ApiResult<List<string>>.CreateFailure("Load failed");

        // Assert
        Assert.False(result.Success);
        Assert.Null(result.Value);
        Assert.Equal("Load failed", result.Message);
        Assert.Equal(ApiErrorCode.Failure, result.ErrorCode);
    }

    [Fact]
    public void ApiResultOfT_CreateFailure_KeepsTheGivenCode()
    {
        // Act
        var result = ApiResult<string>.CreateFailure("Taken", ApiErrorCode.AddressInUse);

        // Assert
        Assert.False(result.Success);
        Assert.Null(result.Value);
        Assert.Equal(ApiErrorCode.AddressInUse, result.ErrorCode);
    }

    [Fact]
    public void ApiResultOfT_OfAValueType_FailsWithItsDefault()
    {
        // Act
        var result = ApiResult<bool>.CreateFailure("Nope");

        // Assert
        Assert.False(result.Success);
        Assert.False(result.Value);
        Assert.Equal(ApiErrorCode.Failure, result.ErrorCode);
    }

    #endregion
}
