namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;

/// <summary>
/// One call to a DSM API: which one, and what it sends.
/// </summary>
public interface IApiParameters
{
    /// <summary>
    /// The API's name in DSM, <c>SYNO.FileStation.List</c> for instance.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// The version of the API to call: its answer and its rights can differ from one to another.
    /// </summary>
    public int Version { get; }

    /// <summary>
    /// What to ask of the API, <c>list</c> or <c>create</c> for instance.
    /// </summary>
    public string Method { get; }

    /// <summary>
    /// The address of the call; <paramref name="path"/> is the one DSM gave for this API at the handshake.
    /// </summary>
    public string BuildUrl(string server, int port, string path);

    /// <summary>
    /// The request body, in the encoding this API accepts: DSM refuses the other one.
    /// </summary>
    public HttpContent ToContent();
}
