using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.EventScheduler;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.EventScheduler;

/// <summary>
/// A task as DSM holds it; a success without data when it has none of that name (measured).
/// </summary>
public class EventTaskResponse : ApiResponseBase<EventTaskName>
{
}
