namespace Askyl.Dsm.WebHosting.Constants.DSM.FileStation;

public static class FileStationDefaults
{
    /// <summary>
    /// Separator of DSM share paths (<c>/share/folder</c>) and of the real paths behind them, whatever the host.
    /// </summary>
    public const char PathSeparator = '/';

    public const string AdditionalPathSizeTimeFields = "[\"real_path\", \"size\", \"time\"]";

    public const string PatternAll = "*";

    public const string PatternDllsExes = "*.dll,*.exe";

    public const string SortByName = "name";

    public const string SortDirectionAsc = "asc";

    public const string TypeAll = "all";

    public const string TypeDirectory = "dir";

    public const string TypeFile = "file";
}
