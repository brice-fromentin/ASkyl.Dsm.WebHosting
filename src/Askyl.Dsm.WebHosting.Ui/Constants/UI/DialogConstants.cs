namespace Askyl.Dsm.WebHosting.Constants.UI;

public static class DialogConstants
{
    /// <summary>
    /// The site form: FluentUI 5's dialog is 600px at most, widened just enough for two columns of fields with their help.
    /// A share of the window stretched short values such as a port across the whole screen.
    /// </summary>
    public const string WidthWebsite = "640px";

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
