namespace Askyl.Dsm.WebHosting.Ui.Data.Results;

/// <summary>
/// Standard error codes for API operations.
/// </summary>
public enum ApiErrorCode
{
    None = 0,

    NotFound = 404,

    /// <summary>
    /// General failure (default error code).
    /// </summary>
    Failure = 500,

    /// <summary>
    /// Operation failed due to invalid state or precondition.
    /// </summary>
    InvalidState = 1001,

    /// <summary>
    /// The application cannot reach its DSM; the connection diagnostic says why.
    /// </summary>
    DsmUnreachable = 1002,

    /// <summary>
    /// Another site has the same host name, protocol and public port: DSM holds one rule per address.
    /// </summary>
    AddressInUse = 1004,

    /// <summary>
    /// Another site has the same name: the configuration holds one site per name.
    /// </summary>
    NameInUse = 1005,

    /// <summary>
    /// Authentication or authorization failed.
    /// </summary>
    Unauthorized = 401,

    BadRequest = 400,

    /// <summary>
    /// The caller was authenticated but lacks the required privilege.
    /// </summary>
    Forbidden = 403
}
