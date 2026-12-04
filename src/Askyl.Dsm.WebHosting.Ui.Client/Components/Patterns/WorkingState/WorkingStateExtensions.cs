namespace Askyl.Dsm.WebHosting.Ui.Client.Components.Patterns.WorkingState;

public static class WorkingStateExtensions
{
    public static WorkingState CreateWorkingState(this WorkingStateBase component, string message)
    {
        return WorkingState.Create(component, message);
    }
}
