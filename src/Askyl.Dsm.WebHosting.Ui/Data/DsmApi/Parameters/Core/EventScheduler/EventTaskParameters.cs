using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.EventScheduler;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.EventScheduler;

/// <summary>
/// One call on a named task: <c>get</c>, <c>run</c> or <c>delete</c>. DSM answers success for a task it does not have.
/// </summary>
public class EventTaskParameters(string method, EventTaskName? entry = null)
    : ApiParametersBase<EventTaskName>(entry)
{
    public override string Name => ApiConstants.CoreEventScheduler;

    public override int Version => 1;

    public override string Method => method;

    protected override bool QuotesStrings => true;
}

/// <summary>
/// Saves a task: <c>create</c> for a new one, which DSM refuses when its name is taken, <c>set</c> to replace one.
/// </summary>
public class EventTaskSaveParameters(string method, EventTask? entry = null)
    : ApiParametersBase<EventTask>(entry)
{
    public override string Name => ApiConstants.CoreEventScheduler;

    public override int Version => 1;

    public override string Method => method;

    protected override bool QuotesStrings => true;
}
