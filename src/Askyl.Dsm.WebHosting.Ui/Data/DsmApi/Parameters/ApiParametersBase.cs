using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Ui.Constants.JSON;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;

/// <summary>
/// Base of DSM API request parameters; T is an init-only record, so no cloning is needed.
/// </summary>
public abstract class ApiParametersBase<T> : IApiParameters where T : class, new()
{
    #region Constants

    private const string ApplicationFormUrlEncoded = "application/x-www-form-urlencoded";

    #endregion

    private ApiParametersBase() => throw new NotImplementedException();

    protected ApiParametersBase(T? entry = null)
    {
        Parameters = entry ?? new();
    }

    #region Reflections Caches

    private static List<PropertyDefinition> Properties { get; } = GetDefinitions();

    private class PropertyDefinition(PropertyInfo info, string customName)
    {
        public PropertyInfo Info { get; } = info;

        public string CustomName { get; } = customName;

        public static PropertyDefinition Create(PropertyInfo info)
            => new(info, info.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? String.Empty);
    }

    private static List<PropertyDefinition> GetDefinitions()
        => [.. typeof(T).GetProperties().Select(PropertyDefinition.Create)];

    #endregion

    public abstract string Name { get; }

    public abstract int Version { get; }

    public abstract string Method { get; }

    public T Parameters { get; }

    /// <summary>
    /// Set by an API that takes its payload as this one JSON field rather than a form field per property.
    /// </summary>
    protected virtual string? JsonParameterName => null;

    /// <summary>
    /// Set by an API whose values are JSON, strings quoted. Raw, DSM refuses them all, or only those that begin as a number
    /// does ("4E7…", "7.5…"), which is worse: a random password did once in a hundred.
    /// </summary>
    protected virtual bool QuotesStrings => false;

    public string BuildUrl(string server, int port, string path)
        => $"https://{server}:{port}/webapi/{path}/{Name}";

    public HttpContent ToContent()
    {
        var jsonParameterName = JsonParameterName;
        var builder = BuildForm(jsonParameterName is not null);

        if (jsonParameterName is not null)
        {
            var serialized = JsonSerializer.Serialize(Parameters, JsonOptionsCache.Options);
            var encoded = Uri.EscapeDataString(serialized);

            builder.Append('&');
            builder.Append(jsonParameterName);
            builder.Append('=');
            builder.Append(encoded);
        }

        return new StringContent(builder.ToString(), Encoding.UTF8, ApplicationFormUrlEncoded);
    }

    private StringBuilder BuildForm(bool skipParameters = false)
    {
        var builder = new StringBuilder();

        builder.Append("api=").Append(Name);
        builder.Append("&version=").Append(Version);
        builder.Append("&method=").Append(Method);

        if (skipParameters)
        {
            return builder;
        }

        foreach (var property in Properties)
        {
            var value = property.Info.GetValue(Parameters);

            if (value is not null)
            {
                var name = (property.CustomName.Length == 0) ? property.Info.Name.ToLowerInvariant() : property.CustomName;
                var serialized = QuotesStrings ? JsonSerializer.Serialize(value, JsonOptionsCache.Options) : SerializeValue(value);

                if (!String.IsNullOrEmpty(serialized))
                {
                    builder.Append('&');
                    builder.Append(name);
                    builder.Append('=');
                    builder.Append(Uri.EscapeDataString(serialized));
                }
            }
        }

        return builder;
    }

    private static string? SerializeValue(object value)
    {
        if (value is IEnumerable and not string)
        {
            return JsonSerializer.Serialize(value, JsonOptionsCache.Options);
        }

        if (value is bool boolValue)
        {
            return boolValue ? "true" : "false";
        }

        var result = value.ToString();

        return String.IsNullOrEmpty(result) ? null : result;
    }
}
