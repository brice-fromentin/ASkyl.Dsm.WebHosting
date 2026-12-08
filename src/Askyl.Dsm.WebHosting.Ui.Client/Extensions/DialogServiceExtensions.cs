using System.Net;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Client.Extensions;

/// <summary>
/// Message boxes for plain text, which is all this application ever shows in them.
/// </summary>
/// <remarks>
/// FluentUI 5 renders the text as sanitized HTML and throws on a stray angle bracket: encoding leaves none to reject.
/// </remarks>
public static class DialogServiceExtensions
{
    extension(IDialogService dialogService)
    {
        /// <summary>
        /// Shows an error message box whose text is displayed as written, never interpreted as HTML.
        /// </summary>
        public Task<DialogResult> ShowErrorTextAsync(string message) => dialogService.ShowErrorAsync(WebUtility.HtmlEncode(message));

        /// <summary>
        /// Shows an information message box whose text is displayed as written, never interpreted as HTML.
        /// </summary>
        public Task<DialogResult> ShowInfoTextAsync(string message) => dialogService.ShowInfoAsync(WebUtility.HtmlEncode(message));

        /// <summary>
        /// Shows a warning message box whose text is displayed as written, never interpreted as HTML.
        /// </summary>
        public Task<DialogResult> ShowWarningTextAsync(string message) => dialogService.ShowWarningAsync(WebUtility.HtmlEncode(message));

        /// <summary>
        /// Shows a confirmation message box whose text is displayed as written; its buttons are Yes and No, so the
        /// text must be a yes-or-no question.
        /// </summary>
        public Task<DialogResult> ShowConfirmationTextAsync(string message) => dialogService.ShowConfirmationAsync(WebUtility.HtmlEncode(message));
    }
}
