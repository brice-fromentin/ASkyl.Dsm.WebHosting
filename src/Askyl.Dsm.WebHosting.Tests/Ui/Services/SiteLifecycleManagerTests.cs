using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Tests for SiteLifecycleManager, through fake IProcessRunner/IProcessHandle.
/// </summary>
[Trait("Category", "FileSystem")]
public class SiteLifecycleManagerTests : IDisposable
{
    private readonly Localizer _localizer = new();
    private readonly ManualTimeProvider _time = new();
    private readonly FakeProcessRunner _processRunner;
    private readonly FakeProcessHandle _processHandle;
    private readonly Mock<IAssemblyRuntimeDetector> _detector;
    private readonly WebSiteConfiguration _configuration;
    private readonly List<ProcessStartInfo> _startedProcesses;
    private readonly string _tempDir;
    private readonly string _tempDll;

    public SiteLifecycleManagerTests()
    {
        _processRunner = new FakeProcessRunner();
        _processHandle = new FakeProcessHandle();
        _detector = new Mock<IAssemblyRuntimeDetector>();
        _startedProcesses = _processRunner.StartedProcesses;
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
                AdditionalEnvironmentVariables = new Dictionary<string, string> { ["CUSTOM_VAR"] = "test" }
            };

            _processRunner.HandleToReturn = _processHandle;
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
        return new SiteLifecycleManager(logger ?? NullLogger<SiteLifecycleManager>.Instance, localizer ?? _localizer, _processRunner, _detector.Object, _time, _configuration);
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
    public async Task StartAsync_LeavesTheCallersSessionAndCultureOutOfTheProcessReaders()
    {
        // The runner starts the output readers (Task.Run inside BeginOutputReadLine), which run as long as the site: they
        // must not keep the session and culture of the administrator who started it. The ambient value stands for any
        // value of the caller's flow, as the browser's session once was
        var ambient = new AsyncLocal<object?> { Value = new() };
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("it-IT");
        Task<(object? Session, string Culture)>? reader = null;
        _processRunner.OnStart = () => reader = Task.Run<(object?, string)>(() => (ambient.Value, CultureInfo.CurrentUICulture.Name));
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
            Assert.Equal([dll], _startedProcesses.Single().ArgumentList);

            manager.Dispose();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task StartAsync_ConfiguresProcessStartInfoCorrectly()
    {
        // Arrange
        var manager = CreateManager();

        // Act
        var result = await manager.StartAsync();
        Assert.True(result.Success);

        // Assert
        var startInfo = _startedProcesses.Single();
        Assert.Equal(SiteLifecycleManager.DotnetExecutable, startInfo.FileName);
        Assert.Equal([_configuration.ApplicationRealPath], startInfo.ArgumentList);
        Assert.Equal(Path.GetDirectoryName(_configuration.ApplicationRealPath), startInfo.WorkingDirectory);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
        Assert.True(startInfo.CreateNoWindow);
        Assert.Equal($"http://localhost:{_configuration.InternalPort}", startInfo.Environment[WebSiteConstants.AspNetCoreUrlsVariable]);
        Assert.Equal(_configuration.Environment, startInfo.Environment[WebSiteConstants.AspNetCoreEnvironmentVariable]);
        Assert.Equal("test", startInfo.Environment["CUSTOM_VAR"]);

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
        // A folder closed to DSM's http group is not a missing file; mode 000 closes it as the missing ACL entry does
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
        _processRunner.ShouldThrow = true;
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
        Assert.True(_processHandle.GracefulShutdownCalled);
        Assert.True(_processHandle.WaitForExitCalled);

        manager.Dispose();
    }

    [Fact]
    public async Task StopAsync_WhenRunning_DisposesTheStoppedProcessHandle()
    {
        // Left to the garbage collector, the handle held the process's pipes after each stop
        var manager = CreateManager();
        await manager.StartAsync();

        await manager.StopAsync();

        Assert.True(_processHandle.Disposed);
        manager.Dispose();
    }

    [Fact]
    public async Task StopAsync_ProcessDoesNotExit_ForceKills()
    {
        // Arrange
        var stubbornHandle = new FakeStubbornProcessHandle();
        _processRunner.HandleToReturn = stubbornHandle;
        var manager = CreateManager();

        await manager.StartAsync();

        // Act
        var result = await manager.StopAsync();

        // Assert
        Assert.True(result.Success);
        Assert.True(stubbornHandle.GracefulShutdownCalled);
        Assert.True(stubbornHandle.KillCalled);

        manager.Dispose();
    }

    [Fact]
    public async Task StopAsync_TheKernelRefusesTheSignal_ReportsTheSiteStopped()
    {
        // ProcessTerminator throws IOException when kill fails: for the package's own child, the process is gone (ESRCH, or
        // EPERM once its id went to another user's process)
        _processHandle.GracefulShutdownFailure = new IOException("Failed to send SIGTERM signal to process. Error code: 1");
        var manager = CreateManager();
        await manager.StartAsync();

        var result = await manager.StopAsync();

        Assert.True(_processHandle.GracefulShutdownCalled);
        Assert.True(result.Success);
        Assert.False(manager.GetRuntimeState().IsRunning);
        Assert.True(_processHandle.Disposed);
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

    [Fact]
    public async Task GetRuntimeState_HandleDisposedMeanwhile_ReturnsStopped()
    {
        // Read without the lock, the handle may be disposed between the read and the call, and Process.HasExited then throws
        var disposed = new Mock<IProcessHandle>();
        disposed.Setup(h => h.HasExited).Throws<InvalidOperationException>();
        _processRunner.HandleToReturn = disposed.Object;
        var manager = CreateManager();
        await manager.StartAsync();

        Assert.False(manager.GetRuntimeState().IsRunning);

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
        await _processHandle.KillCompleted.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.True(_processHandle.KillCalled);
        Assert.False(_processHandle.GracefulShutdownCalled);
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
        _processRunner.HandleToReturn = new FakeProcessHandle();

        _processHandle.Crash(137);

        Assert.Contains("Site 'TestSite' process 9999 exited unexpectedly with code 137", recorder.Messages);
        Assert.False(manager.GetRuntimeState().IsRunning);
        _time.AdvanceInline(RestartDelay - TimeSpan.FromTicks(1));
        Assert.Single(_startedProcesses);

        _time.AdvanceInline(TimeSpan.FromTicks(1));

        Assert.True(manager.GetRuntimeState().IsRunning, "the site was not restarted");
        Assert.Equal(2, _startedProcesses.Count);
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

        running.Crash(1);
        _time.AdvanceInline(RestartDelay);

        var leftStopped = Assert.Single(recorder.Entries, entry => entry.Message.Contains("is left stopped", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, leftStopped.Level);
        Assert.Equal(SiteLifecycleManager.MaxAutomaticRestarts + 1, _startedProcesses.Count);
        Assert.False(manager.GetRuntimeState().IsRunning);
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

        running.Crash(1);
        _time.AdvanceInline(RestartDelay);
        Assert.False(manager.GetRuntimeState().IsRunning);
        var startedByHand = new FakeProcessHandle();
        _processRunner.HandleToReturn = startedByHand;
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
        _processHandle.RaiseExited();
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
        _processHandle.Crash(1);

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
        _processHandle.Crash(1);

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
        manager.Dispose();
    }

    /// <summary>
    /// Crashes the running process and waits out its restart's delay; returns the process restarted.
    /// </summary>
    private FakeProcessHandle CrashAndRestart(SiteLifecycleManager manager, FakeProcessHandle running)
    {
        var restarted = new FakeProcessHandle();
        _processRunner.HandleToReturn = restarted;

        running.Crash(1);
        _time.AdvanceInline(RestartDelay);

        Assert.True(manager.GetRuntimeState().IsRunning, "the site was not restarted");
        return restarted;
    }

    private static string LastRestartMessage(CapturingLogger<SiteLifecycleManager> recorder)
        => recorder.Messages.Last(message => message.Contains("restarts in", StringComparison.Ordinal));

    #endregion

    #region Fake Implementations

    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<ProcessStartInfo> StartedProcesses { get; } = [];
        public IProcessHandle? HandleToReturn;
        public bool ShouldThrow;

        public Action? OnStart;

        public IProcessHandle Start(ProcessStartInfo startInfo)
        {
            StartedProcesses.Add(startInfo);
            OnStart?.Invoke();

            if (ShouldThrow)
            {
                throw new InvalidOperationException("Permission denied");
            }

            var handle = HandleToReturn ?? throw new InvalidOperationException("HandleToReturn not set");
            (handle as FakeProcessHandle)?.SetRunning(true);
            return handle;
        }
    }

    private sealed class FakeProcessHandle : IProcessHandle
    {
        public int FakeId = 9999;
        private bool _isRunning;

        public bool GracefulShutdownCalled { get; private set; }
        public bool WaitForExitCalled { get; private set; }
        public bool KillCalled { get; private set; }
        public bool Disposed { get; private set; }

        /// <summary>
        /// Thrown by the graceful signal when set, as <c>ProcessTerminator</c> throws when the kernel refuses it.
        /// </summary>
        public Exception? GracefulShutdownFailure { get; set; }

        public Task KillCompleted => _killTcs.Task;
        private readonly TaskCompletionSource<bool> _killTcs = new();

        public int Id => FakeId;
        public bool HasExited => !_isRunning;
        public int ExitCode { get; private set; }

        public event EventHandler? Exited;

        internal void SetRunning(bool running)
        {
            _isRunning = running;
        }

        /// <summary>
        /// Ends the process on its own, as a crash or the kernel's OOM killer does, and says so.
        /// </summary>
        public void Crash(int exitCode)
        {
            ExitCode = exitCode;
            _isRunning = false;
            RaiseExited();
        }

        /// <summary>
        /// Raised only when a test says so: after the operation that ended the process, which is when a real handler,
        /// waiting for the site's lock behind that operation, gets to decide.
        /// </summary>
        public void RaiseExited() => Exited?.Invoke(this, EventArgs.Empty);

        public void SendGracefulShutdownSignal()
        {
            GracefulShutdownCalled = true;

            if (GracefulShutdownFailure is not null)
            {
                throw GracefulShutdownFailure;
            }
        }

        /// <summary>
        /// Completes when the process exits after its graceful signal; at once unless a test holds it.
        /// </summary>
        public Task Exit { get; set; } = Task.CompletedTask;

        public async Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            WaitForExitCalled = true;
            await Exit.WaitAsync(cancellationToken);
            _isRunning = false;
        }

        public void Kill()
        {
            KillCalled = true;
            _isRunning = false;
            _killTcs.TrySetResult(true);
        }

        public void Dispose() => Disposed = true;
    }

    /// <summary>
    /// Process handle whose WaitForExitAsync always times out, to test the force-kill fallback.
    /// </summary>
    private sealed class FakeStubbornProcessHandle : IProcessHandle
    {
        private bool _hasExited;
        public int FakeId = 9998;

        public bool GracefulShutdownCalled { get; private set; }
        public bool WaitForExitCalled { get; private set; }
        public bool KillCalled { get; private set; }

        public int Id => FakeId;
        public bool HasExited => _hasExited;
        public int ExitCode => 0;

        public event EventHandler? Exited
        {
            add { }
            remove { }
        }

        public void SendGracefulShutdownSignal()
        {
            GracefulShutdownCalled = true;
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            WaitForExitCalled = true;

            // Simulate timeout - process never exits gracefully
            throw new OperationCanceledException();
        }

        public void Kill()
        {
            KillCalled = true;
            _hasExited = true;
        }

        public void Dispose()
        {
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

        using var manager = new SiteLifecycleManager(recorder, localizer.Object, _processRunner, _detector.Object, _time, _configuration);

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
        _processRunner.OnStart = () =>
        {
            entered.SetResult();
            release.Wait();
        };
        var manager = CreateManager();

        var start = Task.Run(manager.StartAsync);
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
        Assert.True(_processHandle.GracefulShutdownCalled);

        manager.Dispose();
    }

    [Fact]
    public async Task StartAsync_WaitsForAStopInProgress_InsteadOfStartingASecondProcess()
    {
        // A restart from two browsers: the stopping process still holds its port until it exits
        var manager = CreateManager();
        await manager.StartAsync();
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _processHandle.Exit = exit.Task;

        var stop = manager.StopAsync();
        var start = manager.StartAsync();

        try
        {
            Assert.False(start.IsCompleted);
        }
        finally
        {
            exit.SetResult();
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
        _processRunner.OnStart = () =>
        {
            entered.SetResult();
            release.Wait();
        };
        var manager = new SiteLifecycleManager(recorder, _localizer, _processRunner, _detector.Object, _time, _configuration);

        var start = Task.Run(manager.StartAsync);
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
        await _processHandle.KillCompleted.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(_processHandle.GracefulShutdownCalled);
    }

    #endregion
}
