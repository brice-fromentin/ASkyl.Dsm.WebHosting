namespace Askyl.Dsm.WebHosting.Ui.Data.Results;

/// <summary>
/// What a saved site's runtime lacks. The save itself succeeded: this never makes it a failure.
/// </summary>
public enum RuntimeWarning
{
    None = 0,

    /// <summary>
    /// The framework the application targets is not installed: the site cannot start until it is.
    /// </summary>
    FrameworkMissing = 1,

    /// <summary>
    /// No framework could be read from the application's runtimeconfig.json: nothing is checked before it starts.
    /// </summary>
    DetectionFailed = 2
}
