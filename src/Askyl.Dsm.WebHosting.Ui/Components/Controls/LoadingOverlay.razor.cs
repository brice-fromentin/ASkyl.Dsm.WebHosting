using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Ui.Components.Patterns.WorkingState;
using Microsoft.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Controls;

public partial class LoadingOverlay(TimeProvider timeProvider, ILocalizer localizer)
{
    #region Constants

    /// <summary>
    /// After this wait the loading overlay counts the seconds: each DSM call of a login may take
    /// <see cref="ApplicationConstants.DsmLoginTimeoutSeconds"/>, and a still screen that long reads as frozen.
    /// </summary>
    internal const int LoadingElapsedThresholdSeconds = 5;

    // --colorBackgroundOverlay is translucent already: FluentUI's dialogs and ReconnectModal apply it whole
    private const int DimmingPercent = 100;

    static readonly TimeSpan Threshold = TimeSpan.FromSeconds(LoadingElapsedThresholdSeconds);

    // The counter shows whole seconds
    static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    #endregion

    private ITimer? _timer;

    private long _startedAt;

    [Parameter, EditorRequired]
    public WorkingStateBase WorkingState { get; set; } = default!;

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
            _timer = timeProvider.CreateTimer(_ => _ = InvokeAsync(StateHasChanged), null, Threshold, Tick);
        }
    }

    public void Dispose() => StopCounting();

    private void StopCounting()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
