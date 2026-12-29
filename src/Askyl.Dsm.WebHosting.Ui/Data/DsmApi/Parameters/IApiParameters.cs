namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;

public interface IApiParameters
{
    public string Name { get; }

    public int Version { get; }

    public string Method { get; }

    public string BuildUrl(string server, int port, string path);

    /// <summary>
    /// The request body, in the encoding this API accepts: DSM refuses the other one.
    /// </summary>
    public HttpContent ToContent();
}
