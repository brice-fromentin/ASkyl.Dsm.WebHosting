using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.EventScheduler;

/// <summary>
/// A task DSM runs when the NAS starts, as its owner. Every member is sent: DSM refuses a task that lacks one.
/// </summary>
public record EventTask
{
    #region Constants

    private const string BootUpEvent = "bootup";

    private const string ScriptOperation = "script";

    #endregion

    [JsonPropertyName("task_name")]
    public string Name { get; init; } = "";

    /// <summary>
    /// The account's id, as text, against its name.
    /// </summary>
    [JsonPropertyName("owner")]
    public Dictionary<string, string> Owner { get; init; } = [];

    [JsonPropertyName("event")]
    public string Event { get; init; } = BootUpEvent;

    [JsonPropertyName("enable")]
    public bool Enable { get; init; } = true;

    [JsonPropertyName("depend_on_task")]
    public string DependsOnTask { get; init; } = "";

    [JsonPropertyName("pre_task")]
    public string PreTask { get; init; } = "";

    [JsonPropertyName("notify_enable")]
    public bool NotifyEnable { get; init; }

    [JsonPropertyName("notify_mail")]
    public string NotifyMail { get; init; } = "";

    [JsonPropertyName("notify_if_error")]
    public bool NotifyIfError { get; init; }

    [JsonPropertyName("operation_type")]
    public string OperationType { get; init; } = ScriptOperation;

    [JsonPropertyName("operation")]
    public string Operation { get; init; } = "";
}

/// <summary>
/// What names a task in every call but the one that saves it.
/// </summary>
public record EventTaskName
{
    [JsonPropertyName("task_name")]
    public string Name { get; init; } = "";
}
