using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.ReverseProxy;

public record ReverseProxy
{
    #region Constants

    /// <summary>
    /// For connect, read and send alike.
    /// </summary>
    private const int DefaultProxyTimeoutSeconds = 60;

    /// <summary>
    /// 1 means HTTP/1.1.
    /// </summary>
    private const int DefaultProxyHttpVersion = 1;

    #endregion

    [JsonPropertyName("UUID")]
    public Guid? UUID { get; init; }

    [JsonPropertyName("_key")]
    public string? Key { get; init; }

    [JsonPropertyName("backend")]
    public ReverseProxyBackend Backend { get; init; } = default!;

    [JsonPropertyName("customize_headers")]
    public List<ReverseProxyCustomHeader> CustomizeHeaders { get; init; } = [];

    [JsonPropertyName("description")]
    public string Description { get; init; } = default!;

    [JsonPropertyName("frontend")]
    public ReverseProxyFrontend Frontend { get; init; } = default!;

    [JsonPropertyName("proxy_connect_timeout")]
    public int ProxyConnectTimeout { get; init; } = DefaultProxyTimeoutSeconds;

    [JsonPropertyName("proxy_http_version")]
    public int ProxyHttpVersion { get; init; } = DefaultProxyHttpVersion;

    [JsonPropertyName("proxy_intercept_errors")]
    public bool ProxyInterceptErrors { get; init; } = false;

    [JsonPropertyName("proxy_read_timeout")]
    public int ProxyReadTimeout { get; init; } = DefaultProxyTimeoutSeconds;

    [JsonPropertyName("proxy_send_timeout")]
    public int ProxySendTimeout { get; init; } = DefaultProxyTimeoutSeconds;
}
