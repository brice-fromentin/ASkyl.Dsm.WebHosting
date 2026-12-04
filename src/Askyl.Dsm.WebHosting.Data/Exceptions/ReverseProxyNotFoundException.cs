namespace Askyl.Dsm.WebHosting.Data.Exceptions;

/// <summary>
/// Thrown when an update finds no reverse proxy rule, such as one deleted outside the application.
/// </summary>
public sealed class ReverseProxyNotFoundException : Exception
{
    public ReverseProxyNotFoundException(string message)
        : base(message)
    {
    }

    public ReverseProxyNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ReverseProxyNotFoundException() : base()
    {
    }
}
