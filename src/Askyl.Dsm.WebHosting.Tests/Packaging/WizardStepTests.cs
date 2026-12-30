using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Askyl.Dsm.WebHosting.Tests.Ui;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

/// <summary>
/// The step the package adds to Package Center's installation, written by the real build function and run in Node.js the way
/// DSM runs it, against a wizard that only notes what it is asked. Skipped where Node.js is not installed, except on CI,
/// which fails on a skipped test.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class WizardStepTests : IDisposable
{
    #region Constants

    private const string Get = "SYNO.Core.EventScheduler get";

    private const string Confirm = "SYNO.Core.User.PasswordConfirm auth";

    private const string Create = "SYNO.Core.EventScheduler.Root create";

    private const string Set = "SYNO.Core.EventScheduler.Root set";

    /// <summary>
    /// A scenario's vocabulary: DSM shows the step, the administrator types and presses a button, DSM answers its oldest call.
    /// </summary>
    private const string PackageCenter = """
        const step = JSON.parse(require("fs").readFileSync(process.argv[1]))[0];
        const activate = new Function(step.activate_v2), deactivate = new Function(step.deactivate_v2);
        const task = JSON.parse(step.activate_v2.match(/task = (\{.*\});/)[1]);
        const seen = { calls: [], alerts: 0, handedOn: [] }, waiting = [];
        let value = "";
        const field = { getValue: () => value, setValue: text => { value = text; } };
        const owner = {
            sendWebAPI: call => { waiting.push(call); seen.calls.push(`${call.api} ${call.method}`); },
            goNext: () => { seen.handedOn.push(value); }, getMsgBox: () => ({ alert: () => { seen.alerts++; } }),
            setStatusBusy: () => { }, clearStatusBusy: () => { },
        };
        const page = { owner, getForm: () => ({ findField: () => field }) };
        const show = () => { activate(page, owner, "next"); };
        const type = () => { value = "secret"; };
        const press = action => { if (deactivate(page, owner, action)) { seen.handedOn.push(value); } };
        const answer = (success, data) => { const call = waiting.shift(); call.callback.call(call.scope, success, data); };
        const token = { SynoConfirmPWToken: "token" };
        """;

    #endregion

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>
    /// DSM hands what the fields hold to the package's own scripts: whatever the way out of the step, the field is empty.
    /// </summary>
    [NodeTheory]
    // As written by this version, the task takes no password
    [InlineData("show(); answer(true, task);", 1, 0, Get)]
    [InlineData("show(); answer(true, {}); type(); press('next'); answer(true, token); answer(true);", 1, 0, Get, Confirm, Create)]
    [InlineData("show(); answer(true, { ...task, operation: 'older' }); type(); press('next'); answer(true, token); answer(true);", 1, 0, Get, Confirm, Set)]
    // Disabled in DSM, or no longer root's
    [InlineData("show(); answer(true, { ...task, enable: false }); type(); press('next'); answer(true, token); answer(true);", 1, 0, Get, Confirm, Set)]
    [InlineData("show(); answer(true, { ...task, owner: { 1026: 'somebody' } }); type(); press('next'); answer(true, token); answer(true);", 1, 0, Get, Confirm, Set)]
    [InlineData("show(); answer(true, { ...task, event: 'shutdown' }); type(); press('next'); answer(true, token); answer(true);", 1, 0, Get, Confirm, Set)]
    // No password, or the wrong one: the step stays
    [InlineData("show(); answer(true, {}); press('next');", 0, 1, Get)]
    [InlineData("show(); answer(true, {}); type(); press('next'); answer(false, {});", 0, 1, Get, Confirm)]
    // Filled, by hand or by the browser, before DSM says that the task is there
    [InlineData("show(); type(); answer(true, task);", 1, 0, Get)]
    // "Next" pressed before DSM says so: the password's own answer comes once the step is over
    [InlineData("show(); type(); press('next'); answer(true, task); answer(true, token);", 1, 0, Get, Confirm)]
    // Typed again after DSM refused the task, then on the way back
    [InlineData("show(); answer(true, {}); type(); press('next'); answer(true, token); answer(false, { code: 117 }); type(); press('next');", 1, 1, Get, Confirm, Create)]
    [InlineData("show(); answer(true, task); show(); type(); press('next');", 2, 0, Get)]
    [InlineData("show(); answer(true, {}); type(); press('back');", 1, 0, Get)]
    public async Task TheStep_AsksDsm_AndHandsNoPasswordOn(string scenario, int timesHandedOn, int alerts, params string[] calls)
    {
        await BuildAsync();

        foreach (var wizard in (string[])["install_uifile", "upgrade_uifile_fre"])
        {
            using var seen = JsonDocument.Parse(await RunAsync("node", "-e", $"{PackageCenter}\n{scenario}\nconsole.log(JSON.stringify(seen));", Path.Combine(_root.FullName, wizard)));

            Assert.Equal(calls, seen.RootElement.GetProperty("calls").EnumerateArray().Select(call => call.GetString()));
            Assert.Equal(alerts, seen.RootElement.GetProperty("alerts").GetInt32());
            Assert.Equal(Enumerable.Repeat(String.Empty, timesHandedOn), seen.RootElement.GetProperty("handedOn").EnumerateArray().Select(held => held.GetString()));
        }
    }

    [Fact]
    public async Task EveryWizard_HasItsStep_InEveryLanguage()
    {
        await BuildAsync();

        string[] expected = [.. from wizard in (string[])["install", "uninstall", "upgrade"] from language in (string[])["", "_fre"] select $"{wizard}_uifile{language}"];
        Assert.Equal(expected, _root.GetFiles().Select(file => file.Name).Order(StringComparer.Ordinal));
        Assert.All(_root.GetFiles(), file => Assert.Contains($"\\\"task_name\\\":\\\"{ApplicationConstants.SitesTaskName}\\\"", File.ReadAllText(file.FullName), StringComparison.Ordinal));
    }

    #region Helpers

    private Task<string> BuildAsync()
    {
        var source = UiSourceAuditTests.SourceRoot();

        return RunAsync("/bin/bash", "-c", $"""
            set -euo pipefail
            SPK_DIR='{source}/spk-project' SITES_TASK_NAME='{ApplicationConstants.SitesTaskName}'
            eval "$(sed -n '/^create_wizards()/,/^{'}'}/p' '{source}/scripts/build-spk.sh')"
            create_wizards '{_root.FullName}'
            """);
    }

    private static async Task<string> RunAsync(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true })!;
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var output = await process.StandardOutput.ReadToEndAsync(patience.Token);
        await process.WaitForExitAsync(patience.Token);
        Assert.Equal(0, process.ExitCode);

        return output;
    }

    /// <summary>
    /// A theory that runs only where Node.js is installed.
    /// </summary>
    private sealed class NodeTheoryAttribute : TheoryAttribute
    {
        #region Constants

        private const string NoNode = "no node on PATH";

        #endregion

        public NodeTheoryAttribute()
        {
            if (!(Environment.GetEnvironmentVariable("PATH") ?? String.Empty).Split(Path.PathSeparator).Any(folder => File.Exists(Path.Combine(folder, "node"))))
            {
                Skip = NoNode;
            }
        }
    }

    #endregion
}
