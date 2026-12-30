using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.EventScheduler;

/// <summary>
/// What names a task of DSM's Task Scheduler in a call, and tells in the answer that DSM has it.
/// </summary>
public record EventTaskName
{
    [JsonPropertyName("task_name")]
    public string Name { get; init; } = "";
}
