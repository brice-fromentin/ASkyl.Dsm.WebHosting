namespace Askyl.Dsm.WebHosting.Constants.DSM.System;

public static class SystemDefaults
{
    #region Configuration File Paths

    public const string SynoInfoConfPath = "/etc/synoinfo.conf";

    /// <summary>
    /// Holds DSM's HTTPS port.
    /// </summary>
    public const string DsmWebConfigPath = "/usr/syno/etc/www/DSM.json";

    #endregion

    #region Configuration Keys

    /// <summary>
    /// A DSM language code, or <see cref="DefaultLanguage"/> to follow the browser.
    /// </summary>
    public const string KeyLanguage = "language";

    /// <summary>
    /// Object holding the HTTPS settings in DSM.json.
    /// </summary>
    public const string KeyDsmWebConfigSsl = "ssl";

    public const string KeyDsmWebConfigPort = "port";

    #endregion

    #region Loopback Mode

    /// <summary>
    /// Configuration key overriding <see cref="DsmWebConfigPath"/>.
    /// </summary>
    public const string ConfigKeyWebConfigPath = "DsmSettings:WebConfigPath";

    /// <summary>
    /// Configuration key overriding <see cref="SynoInfoConfPath"/>.
    /// </summary>
    public const string ConfigKeySynoInfoPath = "DsmSettings:ConfigPath";

    /// <summary>
    /// Address of DSM on the NAS itself, where nothing on the network can intercept the traffic.
    /// </summary>
    public const string LoopbackAddress = "127.0.0.1";

    /// <summary>
    /// Kernel table of IPv4 TCP sockets, readable by any user.
    /// </summary>
    public const string ProcNetTcpPath = "/proc/net/tcp";

    /// <summary>
    /// State column of a listening socket in /proc/net/tcp (hexadecimal TCP_LISTEN).
    /// </summary>
    public const string ProcNetListenState = "0A";

    #endregion

    #region Default Values

    /// <summary>
    /// DSM's documented default, used when DSM.json gives none.
    /// </summary>
    public const int DefaultHttpsPort = 5001;

    /// <summary>
    /// DSM follows the browser's language.
    /// </summary>
    public const string DefaultLanguage = "def";

    #endregion
}
