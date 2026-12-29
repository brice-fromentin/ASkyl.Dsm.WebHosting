using Askyl.Dsm.WebHosting.Ui.Components.Patterns.WorkingState;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components.Utilities;

namespace Askyl.Dsm.WebHosting.Ui.Components.Controls;

public partial class LoadingOverlay(TimeProvider timeProvider, ILocalizer localizer)
{
    #region Constants

    /// <summary>
    /// After this wait the loading overlay counts the seconds: each DSM call of a login may take
    /// <see cref="ApplicationConstants.DsmLoginTimeoutSeconds"/>, and a still screen that long reads as frozen.
    /// </summary>
    internal const int LoadingElapsedThresholdSeconds = 5;

    static readonly TimeSpan Threshold = TimeSpan.FromSeconds(LoadingElapsedThresholdSeconds);

    // The counter shows whole seconds
    internal static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    #endregion

    private ITimer? _timer;

    private long _startedAt;

    // The spinner's label, and the live region that announces the message
    private readonly string _messageId = Identifier.NewId();

    // The overlay's native dialog hides its content until it opens: the message waits for it, to enter a region already shown
    private bool _overlayOpen;

    [Parameter, EditorRequired]
    public WorkingStateBase WorkingState { get; set; } = default!;

    // Once the dialog reports open, or a tick into the wait at the latest: browsers before Chrome and Edge 132, Firefox 133
    // and Safari 26 fire no toggle event at a dialog
    private bool ShowsMessage => _overlayOpen || (_timer is not null && timeProvider.GetElapsedTime(_startedAt) >= Tick);

    // Null while the wait is short enough not to look frozen
    private TimeSpan? Elapsed => _timer is not null && timeProvider.GetElapsedTime(_startedAt) is var elapsed && elapsed >= Threshold ? elapsed : null;

    // The page re-renders its overlay whenever its working state changes, so this sees every wait start and end
    protected override void OnParametersSet()
    {
        if (!WorkingState.IsWorking)
        {
            StopCounting();
        }
        else if (_timer is null)
        {
            _startedAt = timeProvider.GetTimestamp();
            // From the first tick, for the message's fallback; the counter itself waits for the threshold
            _timer = timeProvider.CreateTimer(_ => _ = InvokeAsync(StateHasChanged), null, Tick, Tick);
        }
    }

    public void Dispose() => StopCounting();

    // Re-rendering here also pins the overlay's Visible to IsWorking against an open event arriving after the wait
    private void OnOverlayToggled(bool open) => _overlayOpen = open;

    private void StopCounting()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
