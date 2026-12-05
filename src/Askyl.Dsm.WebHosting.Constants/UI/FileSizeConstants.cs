namespace Askyl.Dsm.WebHosting.Constants.UI;

public static class FileSizeConstants
{
    #region Byte Calculations

    public const long BytesPerKibibyte = 1024L;

    public const long BytesPerMebibyte = BytesPerKibibyte * 1024L;

    public const long BytesPerGibibyte = BytesPerMebibyte * 1024L;

    #endregion

    #region Unit Suffixes

    public const string BytesSuffix = "B";

    public const string KibibytesSuffix = "KiB";

    public const string MebibytesSuffix = "MiB";

    public const string GibibytesSuffix = "GiB";

    #endregion

    #region Formatting

    /// <summary>
    /// Culture-aware, with thousands grouping.
    /// </summary>
    public const string DecimalFormat = "N2";

    #endregion
}
