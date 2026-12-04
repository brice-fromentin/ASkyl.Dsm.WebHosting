namespace Askyl.Dsm.WebHosting.Constants.UI;

public static class DialogConstants
{
    public const string WidthMedium = "75%";

    public const string WidthLarge = "80%";

    /// <summary>
    /// Fits full version numbers beside the fixed columns; FluentUI 5's default 600px truncated them.
    /// </summary>
    public const string WidthReleases = "680px";

    /// <summary>
    /// Fits the preformatted license texts (82 columns at most) beside the tab list; measured with no horizontal scroll.
    /// </summary>
    public const string WidthLicenses = "820px";
}
