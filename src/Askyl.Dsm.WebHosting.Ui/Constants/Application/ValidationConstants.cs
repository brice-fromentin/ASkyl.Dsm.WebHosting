namespace Askyl.Dsm.WebHosting.Constants.Application;

public static class ValidationConstants
{
    public const int EnvVarKeyMaxLength = 256;

    public const int EnvVarValueMaxLength = 4096;

    /// <summary>
    /// Joins several validation failures into one message.
    /// </summary>
    public const string MessageSeparator = "; ";

    #region Path Validation

    public const string PathTraversalLiteral = "..";

    public const string PathTraversalEncodedDot = "%2e";

    public const string PathTraversalEncodedSlash = "%2f";

    /// <summary>
    /// Decodes to %2e, then '.', through ASP.NET Core's URL decoding.
    /// </summary>
    public const string PathTraversalDoubleEncodedDot = "%252e";

    /// <summary>
    /// Decodes to %2f, then '/', through ASP.NET Core's URL decoding.
    /// </summary>
    public const string PathTraversalDoubleEncodedSlash = "%252f";

    #endregion
}
