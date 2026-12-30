using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.EventScheduler;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.EventScheduler;

/// <summary>
/// One call on a task, by its name.
/// </summary>
public class EventTaskParameters(string method, EventTaskName? entry = null)
    : ApiParametersBase<EventTaskName>(entry)
{
    public override string Name => ApiConstants.CoreEventScheduler;

    public override int Version => 1;

    public override string Method => method;

    protected override bool QuotesStrings => true;
}
