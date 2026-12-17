namespace Askyl.Dsm.WebHosting.Constants.UI;

/// <summary>
/// The JavaScript functions the components call: wwwroot/js defines them, or the browser does (location.replace).
/// </summary>
public static class JsFunctions
{
    /// <summary>
    /// Posts a sign-in ticket to the rotation endpoint (session.js).
    /// </summary>
    public const string SessionRotate = "adwhSession.rotate";

    /// <summary>
    /// Saves a streamed file under a name (files.js).
    /// </summary>
    public const string SaveStream = "adwhFiles.save";

    /// <summary>
    /// Leaves for another page without a history entry.
    /// </summary>
    public const string LocationReplace = "location.replace";
}
