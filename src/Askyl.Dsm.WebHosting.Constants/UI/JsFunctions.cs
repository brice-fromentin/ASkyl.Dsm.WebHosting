namespace Askyl.Dsm.WebHosting.Constants.UI;

/// <summary>
/// The JavaScript functions the components call, as wwwroot/js defines them.
/// </summary>
public static class JsFunctions
{
    /// <summary>
    /// Posts a sign-in ticket to the rotation endpoint (session.js).
    /// </summary>
    public const string SessionRotate = "adwhSession.rotate";

    /// <summary>
    /// Leaves for another page without a history entry.
    /// </summary>
    public const string LocationReplace = "location.replace";
}
