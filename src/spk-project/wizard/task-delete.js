{
    // Any administrator may delete the task, without a password
    var step = arguments[0], owner = step.owner || arguments[1], task = @TASK@;

    if (arguments[2] === "next") {
        owner.sendWebAPI({ api: "SYNO.Core.EventScheduler", method: "delete", version: 1, params: { task_name: task.task_name }, scope: step, callback: function () {} });
    }

    return true;
}
