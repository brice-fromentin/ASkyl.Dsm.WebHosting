using System.Globalization;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Tests for SiteLifecycleManager, through a fake keeper and its processes.
/// </summary>
[Trait("Category", "FileSystem")]
public class SiteLifecycleManagerTests : IDisposable
{
    private readonly Localizer _localizer = new();
    private readonly ManualTimeProvider _time = new();
    private readonly FakeKeeper _keeper;
    private readonly FakeProcessHandle _processHandle;
    private readonly Mock<IAssemblyRuntimeDetector> _detector;
    private readonly WebSiteConfiguration _configuration;
    private readonly List<SiteCommand> _startedProcesses;
    private readonly string _tempDir;
    private readonly string _tempDll;

    public SiteLifecycleManagerTests()
    {
        _keeper = new FakeKeeper();
        _processHandle = new FakeProcessHandle();
        _detector = new Mock<IAssemblyRuntimeDetector>();
        _startedProcesses = _keeper.StartedProcesses;
        _tempDir = Path.Combine(Path.GetTempPath(), $"asl_wh_{Guid.NewGuid():N}");
        _tempDll = Path.Combine(_tempDir, "MyApp.dll");

        try
        {
            Directory.CreateDirectory(_tempDir);
            File.WriteAllText(_tempDll, "");

            _configuration = new WebSiteConfiguration
            {
                Id = Guid.NewGuid(),
                Name = "TestSite",
                ApplicationPath = _tempDir,
                ApplicationRealPath = _tempDll,
                InternalPort = 5001,
                HostName = "test.local",
                Environment = "Production",
                ProcessTimeoutSeconds = 1,
                AdditionalEnvironmentVariables = new Dictionary<string, string> { ["CUSTOM_VAR"] = "test", ["Smtp:Password"] = "secret" }
            };

            _keeper.HandleToReturn = _processHandle;
        }
        catch
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }

            throw;
        }
    }

    private SiteLifecycleManager CreateManager(ILocalizer? localizer = null, ILogger<SiteLifecycleManager>? logger = null)
    {
        return new SiteLifecycleManager(logger ?? NullLogger<SiteLifecycleManager>.Instance, localizer ?? _localizer, _keeper, _detector.Object, _time, _configuration);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort
        }
    }

    #region StartAsync

    [Theory]
    [InlineData(null)]   // Nothing detected, as for a non-.NET file: the start is never blocked
    [InlineData("8.0")]  // A compatible framework
    public async Task StartAsync_WhenStopped_StartsProcessViaRunner(string? detectedChannel)
    {
        // Arrange
        _detector.Setup(d => d.Detect(_configuration.ApplicationRealPath, It.IsAny<IReadOnlyDictionary<string, string>>())).Returns(detectedChannel is null ? null : new AssemblyRuntimeInfo(detectedChannel, true));
        var manager = CreateManager();

        // Act
        var result = await manager.StartAsync();

        // Assert
        Assert.True(result.Success);
        Assert.Single(_startedProcesses);

        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_LeavesTheCallersSessionAndCultureOutOfWhatWatchesTheProcess()
    {
        // Watching the exit lasts as long as the site: it must not keep the session and culture of the administrator who started it. The ambient value stands for any
        // value of the caller's flow, as the browser's session once was
        var ambient = new AsyncLocal<object?> { Value = new() };
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("it-IT");
        Task<(object? Session, string Culture)>? reader = null;
        _processHandle.OnWatched = () => reader = Task.Run<(object?, string)>(() => (ambient.Value, CultureInfo.CurrentUICulture.Name));
        var manager = CreateManager();

        await manager.StartAsync();
        var (session, culture) = await reader!;

        Assert.Null(session);
        Assert.NotEqual("it-IT", culture);

        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_LocalizesItsResultInEachCallersCulture()
    {
        // Each administrator reads the result in their own language, not in that of whoever first touched the site. A
        // probe that answers with the culture, as the resources have only English and French
        var localizer = new Mock<ILocalizer>();
        localizer.Setup(l => l[LK.Error.SiteAlreadyRunning, It.IsAny<object>()]).Returns(() => CultureInfo.CurrentUICulture.Name);
        var manager = CreateManager(localizer.Object);
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("it-IT");
        await manager.StartAsync();

        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
        var result = await manager.StartAsync();

        Assert.Equal("de-DE", result.Message);

        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_HandsAPathWithASpaceAsOneArgument()
    {
        // In Arguments, a space split the path in two: dotnet got the part before it and exited at once, while the start
        // reported a success. A NAS's shared folders often carry spaces
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"adwh my site {Guid.NewGuid():N}")).FullName;

        try
        {
            var dll = Path.Combine(folder, "My App.dll");
            File.WriteAllText(dll, String.Empty);
            _configuration.ApplicationRealPath = dll;
            var manager = CreateManager();

            Assert.True((await manager.StartAsync()).Success);
            Assert.Equal(dll, _startedProcesses.Single().Application);

            manager.Dispose();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task StartAsync_HandsTheKeeperTheSitesCommand()
    {
        // Arrange
        var manager = CreateManager();

        // Act
        var result = await manager.StartAsync();
        Assert.True(result.Success);

        // Assert
        var command = _startedProcesses.Single();
        Assert.Equal(SiteLifecycleManager.DotnetExecutable, command.Program);
        Assert.Equal(_configuration.ApplicationRealPath, command.Application);
        Assert.Equal(Path.GetDirectoryName(_configuration.ApplicationRealPath), command.WorkingDirectory);
        Assert.Equal($"http://localhost:{_configuration.InternalPort}", command.Environment[WebSiteConstants.AspNetCoreUrlsVariable]);
        Assert.Equal(_configuration.Environment, command.Environment[WebSiteConstants.AspNetCoreEnvironmentVariable]);
        Assert.Equal("test", command.Environment["CUSTOM_VAR"]);
        // The same setting to .NET, under a name the keeper's shell can pass on without showing its value to other accounts
        Assert.Equal("secret", command.Environment["Smtp__Password"]);
        Assert.DoesNotContain("Smtp:Password", command.Environment.Keys);

        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_ApplicationNotFound_ReturnsFailure()
    {
        // Arrange
        _configuration.ApplicationRealPath = "/nonexistent/path/app.dll";
        var manager = CreateManager();

        // Act
        var result = await manager.StartAsync();

        // Assert
        Assert.False(result.Success);
        Assert.Empty(_startedProcesses);

        manager.Dispose();
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task StartAsync_ApplicationNotReadable_SaysSoInsteadOfNotFound()
    {
        // A folder closed to the package is not a missing file; mode 000 closes it as a missing ACL entry does
        var closed = Path.Combine(_tempDir, "closed");
        Directory.CreateDirectory(closed);
        _configuration.ApplicationRealPath = Path.Combine(closed, "MyApp.dll");
        File.WriteAllText(_configuration.ApplicationRealPath, String.Empty);
        File.SetUnixFileMode(closed, UnixFileMode.None);
        var manager = CreateManager();

        try
        {
            // Under root the mode would not close the folder
            Assert.Throws<UnauthorizedAccessException>(() => File.OpenRead(_configuration.ApplicationRealPath).Dispose());

            var result = await manager.StartAsync();

            Assert.False(result.Success);
            Assert.Equal(_localizer[LK.Error.ApplicationNotReadable, _configuration.ApplicationPath], result.Message);
            Assert.Empty(_startedProcesses);
        }
        finally
        {
            manager.Dispose();
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task StartAsync_RunnerThrows_ReturnsFailure()
    {
        // Arrange
        _keeper.ShouldThrow = true;
        var manager = CreateManager();

        // Act
        var result = await manager.StartAsync();

        // Assert
        Assert.False(result.Success);

        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_WhenAlreadyRunning_ReturnsFailure()
    {
        // Arrange
        var manager = CreateManager();

        await manager.StartAsync();

        // Act
        var result = await manager.StartAsync();

        // Assert
        Assert.False(result.Success);

        manager.Dispose();
    }

    #endregion

    #region StopAsync

    [Fact]
    public async Task StopAsync_WhenStopped_ReturnsSuccess()
    {
        // Arrange
        var manager = CreateManager();

        // Act
        var result = await manager.StopAsync();

        // Assert
        Assert.True(result.Success);

        manager.Dispose();
    }

    [Fact]
    public async Task StopAsync_WhenRunning_SendsGracefulShutdownAndWaits()
    {
        // Arrange
        var manager = CreateManager();

        await manager.StartAsync();

        // Act
        var result = await manager.StopAsync();

        // Assert
        Assert.True(result.Success);
        Assert.Equal(1, _processHandle.GracefulShutdowns);

        manager.Dispose();
    }

    [Fact]
    public async Task StopAsync_ProcessDoesNotExit_ForceKills()
    {
        // Arrange
        var stubbornHandle = new FakeProcessHandle { IgnoresShutdown = true };
        _keeper.HandleToReturn = stubbornHandle;
        var manager = CreateManager();

        await manager.StartAsync();

        // Act
        var result = await manager.StopAsync();

        // Assert
        Assert.True(result.Success);
        Assert.Equal(1, stubbornHandle.GracefulShutdowns);
        Assert.Equal(1, stubbornHandle.Kills);

        manager.Dispose();
    }

    [Fact]
    public async Task StopAsync_NoKeeperIsLeftToPassTheOrder_ReportsTheSiteStopped()
    {
        // The keeper is gone, and its site with it: there is nobody to pass the order on
        var orphan = new FakeProcessHandle { GracefulShutdownFailure = new IOException("The keeper is not there") };
        _keeper.HandleToReturn = orphan;
        var manager = CreateManager();
        await manager.StartAsync();

        var result = await manager.StopAsync();

        Assert.Equal(1, orphan.GracefulShutdowns);
        Assert.True(result.Success);
        Assert.False(manager.GetRuntimeState().IsRunning);
        manager.Dispose();
    }

    #endregion

    #region GetRuntimeState

    [Fact]
    public void GetRuntimeState_WhenStopped_ReturnsStopped()
    {
        // Arrange
        var manager = CreateManager();

        // Act
        var state = manager.GetRuntimeState();

        // Assert
        Assert.False(state.IsRunning);

        manager.Dispose();
    }

    [Fact]
    public async Task GetRuntimeState_WhenRunning_ReturnsRunning()
    {
        // Arrange
        var manager = CreateManager();

        await manager.StartAsync();

        // Act
        var state = manager.GetRuntimeState();

        // Assert
        Assert.True(state.IsRunning);

        manager.Dispose();
    }

    #endregion

    #region Dispose

    [Fact]
    public async Task Dispose_WhenRunning_ForceKillsProcess()
    {
        // Arrange
        var manager = CreateManager();

        await manager.StartAsync();

        // Act
        manager.Dispose();

        // Wait for the background disposal
        await _processHandle.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.Equal(1, _processHandle.Kills);
        Assert.Equal(0, _processHandle.GracefulShutdowns);
    }

    [Fact]
    public void Dispose_CalledTwice_IsIdempotent()
    {
        // Arrange — the first call also covers disposing a manager that never started
        var manager = CreateManager();

        // Act
        manager.Dispose();
        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_AfterDispose_ReturnsFailure()
    {
        // Arrange
        var manager = CreateManager();
        manager.Dispose();

        // Act
        var result = await manager.StartAsync();

        // Assert
        Assert.False(result.Success);
    }

    [Fact]
    public async Task StopAsync_AfterDispose_ReturnsFailure()
    {
        // Arrange
        var manager = CreateManager();
        manager.Dispose();

        // Act
        var result = await manager.StopAsync();

        // Assert
        Assert.False(result.Success);
    }

    #endregion

    #region Automatic restart

    private static TimeSpan RestartDelay => TimeSpan.FromSeconds(SiteLifecycleManager.AutomaticRestartDelaySeconds);

    [Fact]
    public async Task AnExitNobodyAskedFor_IsLoggedWithItsCode_ThenRestartedAfterTheDelay()
    {
        // A site the kernel killed for memory left no line in the log, and stayed down until someone pressed Start
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        var manager = CreateManager(logger: recorder);
        await manager.StartAsync();
        _keeper.HandleToReturn = new FakeProcessHandle();

        _processHandle.End(137);

        Assert.Contains("Site 'TestSite' exited unexpectedly with code 137", recorder.Messages);
        Assert.False(manager.GetRuntimeState().IsRunning);
        _time.AdvanceInline(RestartDelay - TimeSpan.FromTicks(1));
        Assert.Single(_startedProcesses);

        _time.AdvanceInline(TimeSpan.FromTicks(1));

        Assert.True(SpinWait.SpinUntil(() => manager.GetRuntimeState().IsRunning, TimeSpan.FromSeconds(5)), "the site was not restarted");
        Assert.Equal(2, _startedProcesses.Count);
        manager.Dispose();
    }

    [Fact]
    public async Task AKeeperBroughtBackWhileTheRestartWaits_IsKeptForIt()
    {
        // systemd brings a killed keeper back at once, before the site's own delay is over
        var manager = CreateManager();
        await manager.StartAsync();

        _processHandle.End(137);
        _keeper.Arrive();

        WaitOutTheRestart(manager);
        Assert.Equal(0, _keeper.Dismissals);
        manager.Dispose();
    }

    [Fact]
    public async Task PastItsRestartsWithinTheWindow_TheSiteIsLeftStopped_WithAWarning()
    {
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        var manager = CreateManager(logger: recorder);
        await manager.StartAsync();
        var running = _processHandle;

        for (var restart = 0; restart < SiteLifecycleManager.MaxAutomaticRestarts; restart++)
        {
            running = CrashAndRestart(manager, running);
        }

        EndPastItsRestarts(running);
        _time.AdvanceInline(RestartDelay);

        var leftStopped = Assert.Single(recorder.Entries, entry => entry.Message.Contains("is left stopped", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, leftStopped.Level);
        Assert.Equal(SiteLifecycleManager.MaxAutomaticRestarts + 1, _startedProcesses.Count);
        Assert.False(manager.GetRuntimeState().IsRunning);
        // Its keeper would wait for a site nothing starts again
        Assert.Equal(1, _keeper.Dismissals);
        manager.Dispose();
    }

    [Fact]
    public async Task RestartsOlderThanTheWindow_AreForgotten()
    {
        var manager = CreateManager();
        await manager.StartAsync();
        var running = _processHandle;

        for (var restart = 0; restart < SiteLifecycleManager.MaxAutomaticRestarts; restart++)
        {
            running = CrashAndRestart(manager, running);
        }

        _time.AdvanceInline(TimeSpan.FromMinutes(SiteLifecycleManager.AutomaticRestartWindowMinutes));
        CrashAndRestart(manager, running);

        Assert.Equal(SiteLifecycleManager.MaxAutomaticRestarts + 2, _startedProcesses.Count);
        manager.Dispose();
    }

    [Fact]
    public async Task ARequestedStart_ClearsTheRestartCount()
    {
        // A site left stopped past its restarts, then started by hand, was left stopped at once when it died again
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        var manager = CreateManager(logger: recorder);
        await manager.StartAsync();
        var running = _processHandle;

        for (var restart = 0; restart < SiteLifecycleManager.MaxAutomaticRestarts; restart++)
        {
            running = CrashAndRestart(manager, running);
        }

        EndPastItsRestarts(running);
        _time.AdvanceInline(RestartDelay);
        Assert.False(manager.GetRuntimeState().IsRunning);
        var startedByHand = new FakeProcessHandle();
        _keeper.HandleToReturn = startedByHand;
        Assert.True((await manager.StartAsync()).Success);

        CrashAndRestart(manager, startedByHand);

        Assert.EndsWith($"automatic restart 1 of {SiteLifecycleManager.MaxAutomaticRestarts}", LastRestartMessage(recorder), StringComparison.Ordinal);
        manager.Dispose();
    }

    [Fact]
    public async Task ARefusedStart_KeepsTheRestartCount()
    {
        // The site is already running: nothing was started, so its automatic restarts go on counting
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        var manager = CreateManager(logger: recorder);
        await manager.StartAsync();
        var running = CrashAndRestart(manager, _processHandle);

        Assert.False((await manager.StartAsync()).Success);
        CrashAndRestart(manager, running);

        Assert.EndsWith($"automatic restart 2 of {SiteLifecycleManager.MaxAutomaticRestarts}", LastRestartMessage(recorder), StringComparison.Ordinal);
        manager.Dispose();
    }

    [Fact]
    public async Task ARequestedStop_RestartsNothing()
    {
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        var manager = CreateManager(logger: recorder);
        await manager.StartAsync();

        await manager.StopAsync();
        _time.AdvanceInline(RestartDelay);

        Assert.Single(_startedProcesses);
        Assert.DoesNotContain(recorder.Messages, message => message.Contains("exited unexpectedly", StringComparison.Ordinal));
        manager.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStopOrADisposalDuringTheRestartDelay_CancelsTheRestart(bool disposal)
    {
        // A delete and the host's shutdown end with a disposal
        var manager = CreateManager();
        await manager.StartAsync();
        _processHandle.End(1);

        if (disposal)
        {
            await manager.DisposeAsync();
        }
        else
        {
            await manager.StopAsync();
        }

        _time.AdvanceInline(RestartDelay);

        Assert.Single(_startedProcesses);
        Assert.False(manager.GetRuntimeState().IsRunning);
        manager.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADisabledSite_IsNotRestarted(bool disabledBeforeItsExit)
    {
        // Disabled before its exit, or by an edit while its restart waits: a disabled site never starts
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        _configuration.IsEnabled = !disabledBeforeItsExit;
        var manager = CreateManager(logger: recorder);
        await manager.StartAsync();
        _processHandle.End(1);

        if (!disabledBeforeItsExit)
        {
            var disabled = _configuration.Clone();
            disabled.IsEnabled = false;
            manager.Configuration = disabled;
        }

        _time.AdvanceInline(RestartDelay);

        Assert.Contains(recorder.Messages, message => message.Contains("exited unexpectedly", StringComparison.Ordinal));
        // Disabled before its exit, no restart is even announced
        Assert.Equal(!disabledBeforeItsExit, recorder.Messages.Any(message => message.Contains("restarts in", StringComparison.Ordinal)));
        Assert.Single(_startedProcesses);
        Assert.Equal(1, _keeper.Dismissals);
        manager.Dispose();
    }

    /// <summary>
    /// Crashes the running process and waits out its restart's delay; returns the process restarted.
    /// </summary>
    private FakeProcessHandle CrashAndRestart(SiteLifecycleManager manager, FakeProcessHandle running)
    {
        var restarted = new FakeProcessHandle();
        _keeper.HandleToReturn = restarted;

        running.End(1);
        WaitOutTheRestart(manager);
        return restarted;
    }

    /// <summary>
    /// Waits until the site is left stopped: the restart before may still hold the site's lock.
    /// </summary>
    private void EndPastItsRestarts(FakeProcessHandle running)
    {
        running.End(1);
        Assert.True(SpinWait.SpinUntil(() => _keeper.Dismissals == 1, TimeSpan.FromSeconds(5)), "the site was not left stopped");
    }

    /// <summary>
    /// The restart registers its delay, then opens the application's file, off this thread: the clock moves again when the
    /// first move came too early.
    /// </summary>
    private void WaitOutTheRestart(SiteLifecycleManager manager)
    {
        for (var attempt = 0; attempt < 25; attempt++)
        {
            _time.AdvanceInline(RestartDelay);

            if (SpinWait.SpinUntil(() => manager.GetRuntimeState().IsRunning, TimeSpan.FromMilliseconds(200)))
            {
                return;
            }
        }

        Assert.Fail("the site was not restarted");
    }

    private static string LastRestartMessage(CapturingLogger<SiteLifecycleManager> recorder)
        => recorder.Messages.Last(message => message.Contains("restarts in", StringComparison.Ordinal));

    #endregion

    #region Keeper

    [Fact]
    public async Task KeepersGoneAsSoonAsTheyArrive_AreWaitedForNoMoreThanASiteThatCrashes()
    {
        // The site's code can announce a process of its own, then end it: each one ran the start again, without end, in the
        // interface's own log
        _keeper.IsReady = false;
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        var manager = CreateManager(logger: recorder);
        await manager.StartAsync();

        for (var arrival = 0; arrival < 10; arrival++)
        {
            _keeper.Pass();
        }

        // Behind them all, each having the site's lock in turn
        await manager.StopAsync();
        Assert.Equal(SiteLifecycleManager.MaxAutomaticRestarts + 2, recorder.Messages.Count(message => message.Contains("starts as soon as", StringComparison.Ordinal)));
        Assert.Single(recorder.Messages, message => message.Contains("is left stopped", StringComparison.Ordinal));
        manager.Dispose();
    }

    [Fact]
    public async Task OutsideDsm_ASiteDoesNotStart_AndItsFileIsNotLookedFor()
    {
        // The paths of a local run are the NAS's: the missing file stopped the debugger at each launch
        _keeper.IsAvailable = false;
        _configuration.ApplicationRealPath = $"/volume1/{Guid.NewGuid():N}/App.dll";
        using var thrown = new ThrownExceptions(_configuration.ApplicationRealPath);
        var manager = CreateManager();

        Assert.False((await manager.StartAsync()).Success);

        Assert.Empty(thrown.Seen);
        Assert.Empty(_startedProcesses);
        manager.Dispose();
    }

    [Fact]
    public async Task AStartWithoutAKeeper_HasDsmBringOne_ThenStartsTheSite()
    {
        _keeper.IsReady = false;
        var manager = CreateManager();

        var result = await manager.StartAsync(() =>
        {
            // The site's folder may be a new one: a keeper waits at its pipes, not at those opened before
            Assert.Equal(2, _keeper.Opened.Count);
            _keeper.Arrive();
            return Task.FromResult(ApiResult.CreateSuccess());
        });

        Assert.True(result.Success);
        Assert.Single(_startedProcesses);
        // Brought by this start, not one to send away
        Assert.Equal(0, _keeper.Dismissals);
        manager.Dispose();
    }

    [Theory]
    [InlineData(20, true)]
    [InlineData(Int32.MaxValue, false)]
    public async Task AKeeperDsmIsSlowToBring_IsWaitedFor_AndOneThatNeverComesIsAFailure(int arrivesAfterSeconds, bool starts)
    {
        // DSM answers success for its task whatever becomes of it
        _keeper.IsReady = false;
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        var manager = CreateManager(logger: recorder);
        var launches = 0;

        var start = manager.StartAsync(() =>
        {
            launches++;
            return Task.FromResult(ApiResult.CreateSuccess());
        });

        for (var seconds = 0; !start.IsCompleted; seconds++)
        {
            _keeper.IsReady = seconds >= arrivesAfterSeconds;
            _time.AdvanceInline(TimeSpan.FromSeconds(1));
            await Task.Delay(50);
        }

        var result = await start;
        Assert.Equal(starts, result.Success);
        Assert.Equal(1, launches);
        Assert.Equal(starts ? 1 : 0, _startedProcesses.Count);
        Assert.Equal(starts ? 0 : 1, recorder.Entries.Count(entry => entry.Level == LogLevel.Warning && entry.Message.Contains("no keeper came", StringComparison.Ordinal)));
        Assert.Equal(starts ? null : _localizer[LK.Error.SiteAccountFailed], result.Message);
        manager.Dispose();
    }

    [Fact]
    public async Task ALaunchDsmRefuses_IsTheStartsAnswer()
    {
        _keeper.IsReady = false;
        var manager = CreateManager();

        var result = await manager.StartAsync(() => Task.FromResult(ApiResult.CreateFailure("DSM said no")));

        Assert.False(result.Success);
        Assert.Equal("DSM said no", result.Message);
        Assert.Empty(_startedProcesses);
        manager.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutASession_TheSiteStartsOnceItsKeeperArrives(bool enabled)
    {
        // The NAS starts the package and the sites' task in no known order; an edit may disable the site meanwhile
        _keeper.IsReady = false;
        var manager = CreateManager();

        Assert.True((await manager.StartAsync()).Success);
        Assert.False(manager.GetRuntimeState().IsRunning);

        _configuration.IsEnabled = enabled;
        _keeper.Arrive();

        Assert.True(SpinWait.SpinUntil(() => enabled ? manager.GetRuntimeState().IsRunning : _keeper.Dismissals == 1, TimeSpan.FromSeconds(5)));
        Assert.Equal(enabled ? 1 : 0, _startedProcesses.Count);
        manager.Dispose();
    }

    [Fact]
    public async Task ATaskDsmNeverRan_IsLogged()
    {
        _keeper.IsReady = false;
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        var manager = CreateManager(logger: recorder);
        await manager.StartAsync();

        _time.AdvanceInline(TimeSpan.FromSeconds(SiteLifecycleManager.KeeperExpectedWithinSeconds));

        Assert.Contains(recorder.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("is still stopped", StringComparison.Ordinal));
        manager.Dispose();
    }

    [Fact]
    public async Task AKeeperNobodyAskedFor_IsSentAway()
    {
        // DSM's task brings the keeper of every site when the NAS starts, those left stopped included
        _keeper.IsReady = false;
        var manager = CreateManager();
        await manager.ConnectAsync();

        _keeper.Arrive();

        Assert.True(SpinWait.SpinUntil(() => _keeper.Dismissals == 1, TimeSpan.FromSeconds(5)));
        Assert.Empty(_startedProcesses);
        manager.Dispose();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedStart_LeavesNoKeeperWaiting(bool keeperIsThere)
    {
        // With the NAS, a site whose application is gone: its keeper once waited for ever, there already or arriving after
        File.Delete(_tempDll);
        _keeper.IsReady = keeperIsThere;
        var manager = CreateManager();

        Assert.False((await manager.StartAsync()).Success);

        if (!keeperIsThere)
        {
            _keeper.Arrive();
        }

        Assert.True(SpinWait.SpinUntil(() => _keeper.Dismissals == 1, TimeSpan.FromSeconds(5)));
        Assert.Empty(_startedProcesses);
        manager.Dispose();
    }

    [Fact]
    public async Task ASecondKeeper_BringsTheSiteBack()
    {
        // The first one was killed, with its site: the one systemd starts instead was sent away as if nobody wanted it
        var manager = CreateManager();
        await manager.StartAsync();

        _processHandle.IsLost = true;
        _keeper.Arrive();
        CrashAndRestart(manager, _processHandle);

        Assert.Equal(2, _startedProcesses.Count);
        Assert.Equal(0, _keeper.Dismissals);
        manager.Dispose();
    }

    [Fact]
    public async Task AKeeperThatArrives_IsEnough_WhateverDsmAnswered()
    {
        // One left waiting for the package reports at once, whatever comes of DSM's task
        _keeper.IsReady = false;
        var manager = CreateManager();

        var result = await manager.StartAsync(() =>
        {
            _keeper.IsReady = true;
            return Task.FromResult(ApiResult.CreateFailure("DSM refused"));
        });

        Assert.True(result.Success);
        manager.Dispose();
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task AStop_SendsTheKeeperAway_UnlessTheSiteIsToStartAgain(bool keepKeeper, int dismissals)
    {
        var manager = CreateManager();
        await manager.StartAsync();

        Assert.True((await manager.StopAsync(keepKeeper)).Success);

        Assert.Equal(1, _processHandle.GracefulShutdowns);
        Assert.Equal(dismissals, _keeper.Dismissals);
        manager.Dispose();
    }

    #endregion

    #region Fake Implementations

    /// <summary>
    /// The one keeper of every account, there from the start unless a test says otherwise.
    /// </summary>
    private sealed class FakeKeeper : ISiteKeeper, ISiteKeepers
    {
        public List<SiteCommand> StartedProcesses { get; } = [];

        public List<string> Opened { get; } = [];

        public int Dismissals { get; private set; }

        public bool IsReady { get; set; } = true;

        public event EventHandler? Ready;

        public void Arrive()
        {
            IsReady = true;
            Ready?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// There when it says so, gone when it is looked for.
        /// </summary>
        public void Pass() => Ready?.Invoke(this, EventArgs.Empty);

        public void Dismiss() => Dismissals++;

        public void Dispose()
        {
        }

        public ISiteKeeper Open(string account)
        {
            Opened.Add(account);
            return this;
        }

        public bool IsAvailable { get; set; } = true;

        public bool HasAccount(string account) => false;

        public Task CreateFolderAsync(string account, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteFolderAsync(string account) => Task.CompletedTask;

        /// <summary>
        /// The next process started; each one after it is new.
        /// </summary>
        public FakeProcessHandle? HandleToReturn;

        public bool ShouldThrow;

        public Action? OnStart;

        public IProcessHandle Start(SiteCommand command)
        {
            StartedProcesses.Add(command);
            OnStart?.Invoke();

            if (ShouldThrow)
            {
                throw new InvalidOperationException("Permission denied");
            }

            var next = HandleToReturn ?? new FakeProcessHandle();
            HandleToReturn = null;
            return next;
        }
    }

    #endregion

    #region Framework detection

    [Fact]
    public async Task StartAsync_IncompatibleFramework_ReturnsFailure()
    {
        // Arrange: checked under the site's own variables, whose DOTNET_ROLL_FORWARD .NET applies
        _detector.Setup(d => d.Detect(_configuration.ApplicationRealPath, _configuration.AdditionalEnvironmentVariables))
            .Returns(new AssemblyRuntimeInfo("9.0", false));
        var manager = CreateManager();

        // Act
        var result = await manager.StartAsync();

        // Assert
        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.RuntimeNotInstalled, "9.0"], result.Message);
        Assert.Empty(_startedProcesses);

        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_IncompatibleFramework_LogsInEnglishNotTheLocalizedMessage()
    {
        // The result is localized for the user; the log stays in English, greppable whatever the NAS's language.
        const string localized = "MESSAGE-LOCALISE-QUI-NE-DOIT-PAS-ETRE-JOURNALISE";

        var recorder = new CapturingLogger<SiteLifecycleManager>();

        _detector.Setup(d => d.Detect(_configuration.ApplicationRealPath, It.IsAny<IReadOnlyDictionary<string, string>>()))
            .Returns(new AssemblyRuntimeInfo("9.0", false));
        var localizer = new Mock<ILocalizer>();
        localizer.Setup(l => l[LK.Error.RuntimeNotInstalled, "9.0"]).Returns(localized);

        using var manager = new SiteLifecycleManager(recorder, localizer.Object, _keeper, _detector.Object, _time, _configuration);

        // Act
        var result = await manager.StartAsync();

        // Assert — the caller still gets the localized text.
        Assert.Equal(localized, result.Message);

        var blocked = Assert.Single(recorder.Messages, m => m.Contains("Cannot start site", StringComparison.Ordinal));

        Assert.DoesNotContain(localized, blocked, StringComparison.Ordinal);
        Assert.Contains("9.0", blocked, StringComparison.Ordinal);
        Assert.Contains(_configuration.Name, blocked, StringComparison.Ordinal);
    }

    #endregion

    #region Concurrent execution

    [Fact]
    public async Task ConcurrentStartCalls_ExecuteSequentiallyWithoutRaces()
    {
        // Arrange
        _detector.Setup(d => d.Detect(_configuration.ApplicationRealPath, It.IsAny<IReadOnlyDictionary<string, string>>())).Returns((AssemblyRuntimeInfo?)null);
        var manager = CreateManager();

        // Act - fire 5 concurrent start calls
        var tasks = Enumerable.Range(0, 5)
            .Select(_ => manager.StartAsync())
            .ToList();

        var results = await Task.WhenAll(tasks);

        // Assert - first call succeeds, rest fail (already running)
        Assert.Single(results, r => r.Success);
        Assert.Equal(4, results.Count(r => !r.Success));

        manager.Dispose();
    }

    [Fact]
    public async Task ConcurrentStartAndStop_QueueCommandsCorrectly()
    {
        // Arrange
        _detector.Setup(d => d.Detect(_configuration.ApplicationRealPath, It.IsAny<IReadOnlyDictionary<string, string>>())).Returns((AssemblyRuntimeInfo?)null);
        var manager = CreateManager();

        // Act - interleave start/stop concurrently
        var tasks = new[]
        {
            manager.StartAsync(),
            manager.StartAsync(),
            manager.StopAsync(),
            manager.StartAsync(),
        };

        var results = await Task.WhenAll(tasks);

        // Assert - at least one succeeded (the lock serializes them)
        Assert.Contains(results, r => r.Success);

        manager.Dispose();
    }

    [Fact]
    public async Task StartStopStartStop_Sequence_ExecutesWithoutStateLeakage()
    {
        // Arrange
        _detector.Setup(d => d.Detect(_configuration.ApplicationRealPath, It.IsAny<IReadOnlyDictionary<string, string>>())).Returns((AssemblyRuntimeInfo?)null);
        var manager = CreateManager();

        // Act - first lifecycle cycle
        var start1 = await manager.StartAsync();
        var stop1 = await manager.StopAsync();

        // Act - second lifecycle cycle
        var start2 = await manager.StartAsync();
        var stop2 = await manager.StopAsync();

        // Assert - all succeed, process started twice
        Assert.True(start1.Success);
        Assert.True(stop1.Success);
        Assert.True(start2.Success);
        Assert.True(stop2.Success);
        Assert.Equal(2, _startedProcesses.Count);

        manager.Dispose();
    }

    [Fact]
    public async Task StopAsync_WaitsForAStartInProgress_ThenStopsItsProcess()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _keeper.OnStart = () =>
        {
            entered.SetResult();
            release.Wait();
        };
        var manager = CreateManager();

        var start = Task.Run(() => manager.StartAsync());
        // Bounded: a start that never reached the runner would otherwise hang the test host instead of failing
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stop = manager.StopAsync();

        try
        {
            Assert.False(stop.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        Assert.True((await start).Success);
        Assert.True((await stop).Success);
        Assert.Equal(1, _processHandle.GracefulShutdowns);

        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_WaitsForAStopInProgress_InsteadOfStartingASecondProcess()
    {
        // A restart from two browsers: the stopping process still holds its port until it exits
        var stopping = new FakeProcessHandle { IgnoresShutdown = true };
        _keeper.HandleToReturn = stopping;
        var manager = CreateManager();
        await manager.StartAsync();

        var stop = manager.StopAsync();
        var start = manager.StartAsync();

        try
        {
            Assert.False(start.IsCompleted);
        }
        finally
        {
            stopping.End(0);
        }

        Assert.True((await stop).Success);
        Assert.True((await start).Success);
        Assert.Equal(2, _startedProcesses.Count);

        manager.Dispose();
    }

    [Fact]
    public async Task Dispose_DuringAStart_WaitsForIt_ThenKillsItsProcess()
    {
        var recorder = new CapturingLogger<SiteLifecycleManager>();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _keeper.OnStart = () =>
        {
            entered.SetResult();
            release.Wait();
        };
        var manager = new SiteLifecycleManager(recorder, _localizer, _keeper, _detector.Object, _time, _configuration);

        var start = Task.Run(() => manager.StartAsync());
        // Bounded: a start that never reached the runner would otherwise hang the test host instead of failing
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        manager.Dispose();

        try
        {
            Assert.DoesNotContain(recorder.Messages, message => message.StartsWith("Disposing", StringComparison.Ordinal));
        }
        finally
        {
            release.Set();
        }

        Assert.True((await start).Success);
        await _processHandle.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, _processHandle.GracefulShutdowns);
    }

    #endregion
}
