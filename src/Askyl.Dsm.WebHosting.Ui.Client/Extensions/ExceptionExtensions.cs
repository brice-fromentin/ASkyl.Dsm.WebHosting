namespace Askyl.Dsm.WebHosting.Ui.Client.Extensions;

/// <summary>
/// Tells the failures that mean the server never answered from the ones it reported.
/// </summary>
public static class ExceptionExtensions
{
    extension(Exception exception)
    {
        /// <summary>
        /// The browser's HttpClient timing out (TaskCanceledException) or not reaching the server; uncaught, Blazor
        /// reads the first as a cancelled task and shows its "unhandled error" bar for the second.
        /// </summary>
        public bool IsNoAnswer => exception is TaskCanceledException or HttpRequestException;
    }
}
