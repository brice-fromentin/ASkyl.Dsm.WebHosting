# The step a wizard of Package Center adds, in one language: "save" for an installation or an upgrade, "delete" for an uninstall.
# Inputs: $wizard, $name (the task's), $texts, and the three scripts of the steps.
{
    task_name: $name, owner: { "0": "root" }, event: "bootup", enable: true, depend_on_task: "", pre_task: "",
    notify_enable: false, notify_mail: "", notify_if_error: false, operation_type: "script",
    operation: "/bin/sh /var/packages/AskylWebHosting/scripts/start-sites.sh"
} as $task
| def fill: split("@TASK@") | join($task | tojson) | split("@TEXTS@") | join($texts | tojson);
if $wizard == "save" then
    [{
        step_title: $texts.title,
        items: [
            { desc: $texts.save },
            { type: "password", subitems: [{ key: "adwh_password", desc: $texts.password }] }
        ],
        activate_v2: ($check | fill),
        deactivate_v2: ($save | fill)
    }]
else
    [{ step_title: $texts.title, items: [{ desc: $texts.delete }], deactivate_v2: ($delete | fill) }]
end
