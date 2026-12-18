namespace Askyl.Dsm.WebHosting.Ui.Components.Dialogs;

public static partial class FileSelectionDialogLog
{
    /// <summary>
    /// Logs a failed JS interop call.
    /// </summary>
    [LoggerMessage(EventId = 7100001, Level = LogLevel.Warning, Message = "JS interop call failed")]
    public static partial void JsInteropFailed(this ILogger<FileSelectionDialog> logger, Exception exception);
}
