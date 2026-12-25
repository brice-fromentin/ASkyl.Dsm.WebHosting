{
    // A button of the step is pressed: false stays on it. DSM confirms the password, and its token lets the task be root's
    var step = arguments[0], owner = step.owner || arguments[1], action = arguments[2], task = @TASK@, texts = @TEXTS@;

    if (action !== "next" || step.taskReady) {
        return true;
    }

    var tell = function (text) {
        owner.clearStatusBusy();
        owner.getMsgBox().alert(texts.title, text);
    };
    var field = step.getForm().findField("adwh_password"), password = field.getValue();

    if (!password) {
        tell(texts.password_needed);
        return false;
    }

    // DSM hands what the fields hold to the package's own scripts
    field.setValue("");
    owner.setStatusBusy();

    step.call("SYNO.Core.User.PasswordConfirm", "auth", 2, { password: password }, function (confirmed, answer) {
        if (!confirmed) {
            tell(texts.password_refused);
            return;
        }

        var saved = Object.assign({ SynoConfirmPWToken: answer.SynoConfirmPWToken }, task);

        step.call("SYNO.Core.EventScheduler.Root", step.taskExists ? "set" : "create", 1, saved, function (success, refusal) {
            if (success) {
                owner.clearStatusBusy();
                step.goOn();
                return;
            }

            // The package installs all the same: its next installation asks again
            step.taskReady = true;
            tell(texts.task_refused.replace("{code}", refusal && refusal.code));
        });
    });

    return false;
}
