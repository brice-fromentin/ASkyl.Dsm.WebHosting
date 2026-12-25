using Askyl.Dsm.WebHosting.Constants.DSM.API;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.EventScheduler;

/// <summary>
/// One call on a task: <c>run</c> or <c>delete</c> with its name, <c>create</c> with all it is.
/// </summary>
public class EventTaskParameters<T>(string method, T? entry = null)
    : ApiParametersBase<T>(entry) where T : class, new()
{
    public override string Name => ApiConstants.CoreEventScheduler;

    public override int Version => 1;

    public override string Method => method;

    protected override bool QuotesStrings => true;
}
