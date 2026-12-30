using Microsoft.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Patterns.WorkingState;

/// <summary>
/// A component whose <c>LoadingOverlay</c> shows while it works.
/// </summary>
public abstract class WorkingStateBase : ComponentBase
{
    public bool IsWorking { get; set; }

    public string Message { get; set; } = String.Empty;

    /// <summary>
    /// Shows the overlay with <paramref name="message"/> until the returned scope is disposed, once however often.
    /// </summary>
    protected IDisposable CreateWorkingState(string message)
    {
        IsWorking = true;
        Message = message;
        StateHasChanged();

        return new WorkScope(this);
    }

    /// <summary>
    /// Replaces the message of the work under way, whose counter goes on.
    /// </summary>
    protected void ShowStep(string message)
    {
        Message = message;
        StateHasChanged();
    }

    private void StopWorking()
    {
        IsWorking = false;
        StateHasChanged();
    }

    private sealed class WorkScope(WorkingStateBase component) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            component.StopWorking();
        }
    }
}
