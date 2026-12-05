namespace Askyl.Dsm.WebHosting.Data.Exceptions;

/// <summary>
/// Thrown when a FileStation API call fails or returns an invalid response.
/// </summary>
public sealed class FileStationApiException : InvalidOperationException
{
    public int? ErrorCode { get; }

    public bool? Success { get; }

    public string? Path { get; }

    public FileStationApiException()
        : base("FileStation API call failed.")
    {
    }

    public FileStationApiException(string message)
        : base(message)
    {
    }

    public FileStationApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public FileStationApiException(string message, bool? success, int? errorCode, string? path = null)
        : base(message)
    {
        Success = success;
        ErrorCode = errorCode;
        Path = path;
    }
}
