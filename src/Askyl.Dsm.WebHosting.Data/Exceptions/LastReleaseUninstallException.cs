namespace Askyl.Dsm.WebHosting.Data.Exceptions;

/// <summary>
/// Thrown when uninstalling the last release of a configured channel, which would leave the application without a runtime.
/// </summary>
public sealed class LastReleaseUninstallException : InvalidOperationException
{
    public string Version { get; } = String.Empty;

    public string Channel { get; } = String.Empty;

    public LastReleaseUninstallException(string version, string channel)
        : base($"Cannot uninstall ASP.NET Core {version}: it's the only installed release for channel {channel}.")
    {
        Version = version ?? throw new ArgumentNullException(nameof(version));
        Channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    public LastReleaseUninstallException(string version, string channel, string message)
        : base(message)
    {
        Version = version ?? throw new ArgumentNullException(nameof(version));
        Channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    public LastReleaseUninstallException(string version, string channel, string message, Exception innerException)
        : base(message, innerException)
    {
        Version = version ?? throw new ArgumentNullException(nameof(version));
        Channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    public LastReleaseUninstallException() : base()
    {
    }

    public LastReleaseUninstallException(string? message) : base(message)
    {
    }

    public LastReleaseUninstallException(string? message, Exception? innerException) : base(message, innerException)
    {
    }
}
