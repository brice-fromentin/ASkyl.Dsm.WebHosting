using System.Net;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Network;

/// <summary>
/// Tells who owns a loopback listener, so a port an unprivileged process could bind is never taken for DSM.
/// </summary>
public interface IRootListenerProbe
{
    /// <summary>
    /// True when a root-owned socket is listening on the loopback address (or on every address) at the port.
    /// </summary>
    bool IsRootListening(IPAddress loopbackAddress, int port);
}

/// <summary>
/// Reads /proc/net/tcp, readable by any user; IPv4 only, as DSM is reached on 127.0.0.1. Anything unreadable or
/// unparsable counts as not root-owned, so it fails closed (always false off Linux).
/// </summary>
public sealed class ProcNetTcpRootListenerProbe(IFileReader fileReader) : IRootListenerProbe
{
    #region Constants

    /// <summary>
    /// Kernel table of IPv4 TCP sockets, readable by any user.
    /// </summary>
    internal const string ProcNetTcpPath = "/proc/net/tcp";

    /// <summary>
    /// State column of a listening socket in /proc/net/tcp (hexadecimal TCP_LISTEN).
    /// </summary>
    private const string ProcNetListenState = "0A";

    // Columns of a row: sl, local_address, rem_address, st, queues, timer, retransmits, uid
    const int LocalAddressColumn = 1;

    const int StateColumn = 3;

    const int UidColumn = 7;

    const string RootUid = "0";

    #endregion

    public bool IsRootListening(IPAddress loopbackAddress, int port)
    {
        try
        {
            if (!fileReader.FileExists(ProcNetTcpPath))
            {
                return false;
            }

            var bytes = loopbackAddress.GetAddressBytes();
            var wildcard = new string('0', bytes.Length * 2);
            var exact = Convert.ToHexString([.. bytes.Chunk(4).SelectMany(word => word.Reverse())]);
            var portHex = port.ToString("X4");

            return fileReader.ReadAllLines(ProcNetTcpPath).Any(row => row.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > UidColumn } columns
                && columns[StateColumn] == ProcNetListenState
                && columns[UidColumn] == RootUid
                && columns[LocalAddressColumn].Split(':') is [var address, var listenPort]
                && listenPort == portHex
                && (address == wildcard || address == exact));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
