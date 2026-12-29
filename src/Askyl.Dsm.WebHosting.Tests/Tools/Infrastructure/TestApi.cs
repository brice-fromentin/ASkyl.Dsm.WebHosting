using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;

/// <summary>
/// A DSM call with nothing of an API's own, for tests of the transport around it.
/// </summary>
public sealed class TestParameters : IApiParameters
{
    public string Name => "test";
    public int Version => 1;
    public string Method => "test";

    public string BuildUrl(string server, int port, string path) => $"https://{server}:{port}/webapi/{path}/test";

    public HttpContent ToContent() => new StringContent("api=test&version=1&method=test");
}

/// <summary>
/// DSM's answer reduced to its success flag.
/// </summary>
public sealed class TestResponse : IApiResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }
    public ApiError? Error => null;
}
