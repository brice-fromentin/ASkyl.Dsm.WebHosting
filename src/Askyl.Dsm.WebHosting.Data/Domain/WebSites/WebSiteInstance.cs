using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Domain.WebSites;

/// <summary>
/// A website and its running state, as the dashboard shows it.
/// </summary>
public class WebSiteInstance
{
    /// <summary>
    /// Guid.Empty until the configuration is persisted.
    /// </summary>
    public Guid Id => Configuration.Id;

    /// <summary>
    /// Source of truth for the instance's identity; settable because an edit replaces it.
    /// </summary>
    public WebSiteConfiguration Configuration { get; set; } = new();

    /// <summary>
    /// The running state sent to clients, which never receive <see cref="Process"/>.
    /// </summary>
    public bool IsRunning { get; set; }

    [JsonIgnore]
    public ProcessInfo? Process { get; set; }

    public WebSiteInstance()
    {
    }

    public WebSiteInstance(WebSiteConfiguration configuration)
    {
        Configuration = configuration;
    }

    /// <summary>
    /// The .NET channel (e.g. "8.0") the assembly requires, detected at runtime and never persisted.
    /// </summary>
    public string? RequiredFramework { get; set; }
}
