{
    // The step is shown: DSM may have the task already, as this version writes it, and then asks for nothing
    var step = arguments[0], owner = step.owner || arguments[1], task = @TASK@;

    step.call = function (api, method, version, params, done) {
        owner.sendWebAPI({
            api: api, method: method, version: version, params: params, encryption: ["password"], scope: step,
            // An answer that comes once the step is over is nobody's: "Next" may be pressed before DSM's first one
            callback: function (success, data) {
                if (!step.taskReady) {
                    done(success, data);
                }
            }
        });
    };
    // Taken once, whatever happens next: DSM hands what the fields hold to the package's own scripts
    step.takePassword = function () {
        var field = step.getForm().findField("adwh_password"), password = field.getValue();

        field.setValue("");
        return password;
    };
    step.goOn = function () {
        step.takePassword();
        step.taskReady = true;
        owner.clearStatusBusy();
        owner.goNext(step.nextId);
    };

    // Back on it from the next one
    if (step.taskReady) {
        return;
    }

    step.call("SYNO.Core.EventScheduler", "get", 1, { task_name: task.task_name }, function (success, found) {
        step.taskExists = Boolean(success && found && found.task_name);

        if (step.taskExists && found.operation === task.operation && found.event === task.event && found.enable && found.owner && found.owner["0"]) {
            step.goOn();
        }
    });
}
