using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;

/// <summary>
/// Marker interface for all API response types — provides compile-time access to Success and Error.
/// </summary>
public interface IApiResponse
{
    /// <summary>
    /// DSM's own verdict; it answers HTTP 200 either way.
    /// </summary>
    bool Success { get; }

    /// <summary>
    /// Why DSM refused; null when it did not say, or did not refuse.
    /// </summary>
    ApiError? Error { get; }
}

public class ApiResponseBase<T> : IApiResponse where T : class, new()
{
    [JsonPropertyName("data")]
    public T? Data { get; init; }

    [JsonPropertyName("error")]
    public ApiError? Error { get; init; }

    [JsonPropertyName("success")]
    public bool Success { get; init; }
}

public class ApiError
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("errors")]
    public ApiErrors? Errors { get; init; }
}

public class ApiErrors
{
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    [JsonPropertyName("index")]
    public int[]? Index { get; init; }

    /// <summary>
    /// The shared folder at which DSM stopped a change of permissions. Only the code says whether it is the cause.
    /// </summary>
    [JsonPropertyName("fail_share")]
    public string? FailedShare { get; init; }
}
