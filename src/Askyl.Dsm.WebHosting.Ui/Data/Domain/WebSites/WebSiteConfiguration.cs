using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Network;

namespace Askyl.Dsm.WebHosting.Data.Domain.WebSites;

public sealed class WebSiteConfiguration
{
    #region Constants

    private const string DefaultEnvironment = "Production";

    #endregion

    #region General

    /// <summary>
    /// Guid.Empty until the configuration is persisted.
    /// </summary>
    public Guid Id { get; set; } = Guid.Empty;

    public string Name { get; set; } = "";

    #endregion

    #region Application

    public string ApplicationPath { get; set; } = "";

    public string ApplicationRealPath { get; set; } = "";

    /// <summary>
    /// 0 until the server assigns one from the package's range, when the site is added; kept on every edit.
    /// </summary>
    public int InternalPort { get; set; }

    public string Environment { get; set; } = DefaultEnvironment;

    public bool IsEnabled { get; set; } = true;

    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// Graceful shutdown timeout in seconds.
    /// </summary>
    public int ProcessTimeoutSeconds { get; set; } = WebSiteConstants.DefaultProcessTimeoutSeconds;

    public Dictionary<string, string> AdditionalEnvironmentVariables { get; set; } = [];

    #endregion

    #region Reverse Proxy

    public string HostName { get; set; } = "";

    public int PublicPort { get; set; } = WebSiteConstants.DefaultPublicPort;

    public ProtocolType Protocol { get; set; } = ProtocolType.HTTPS;

    public bool EnableHSTS { get; set; } = true;

    #endregion

    #region Copy

    /// <summary>
    /// A copy to edit, sharing nothing the edit could change. Fields are copied one by one, so a property added later is
    /// copied too; the dictionary is the only mutable member and gets its own.
    /// </summary>
    public WebSiteConfiguration Clone()
    {
        var copy = (WebSiteConfiguration)MemberwiseClone();
        copy.AdditionalEnvironmentVariables = new(AdditionalEnvironmentVariables);

        return copy;
    }

    #endregion
}
