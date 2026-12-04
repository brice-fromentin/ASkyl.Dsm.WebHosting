namespace Askyl.Dsm.WebHosting.Data.Exceptions;

/// <summary>
/// Thrown when a channel-sensitive operation runs without a configured channel.
/// </summary>
public sealed class MissingChannelConfigurationException : InvalidOperationException
{
    public MissingChannelConfigurationException()
        : base("Configured ChannelVersion is missing; aborting operation to avoid accidental removal of the last release.")
    {
    }

    public MissingChannelConfigurationException(string message)
        : base(message)
    {
    }

    public MissingChannelConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
