using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Reloads the DSM settings when DSM.json changes: Control Panel moves DSM's port with an nginx reload that restarts
/// no package, so the file is the only signal. Nothing is watched where its directory is missing (a developer machine).
/// </summary>
/// <param name="configuration">Application configuration, which may override the file's path.</param>
public sealed partial class DsmWebConfigurationWatcher(IDsmSettingsService settings, IConfiguration configuration, ILogger<DsmWebConfigurationWatcher> logger) : IHostedService, IDisposable
{
    readonly string _path = DsmSettingsService.WebConfigPath(configuration);

    FileSystemWatcher? _watcher;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Path.GetDirectoryName(_path) is { Length: > 0 } directory && Directory.Exists(directory))
        {
            // Whether DSM rewrites the file in place or replaces it, one of these fires
            _watcher = new(directory, Path.GetFileName(_path));
            _watcher.Changed += OnChanged;
            _watcher.Created += OnChanged;
            _watcher.Renamed += OnChanged;
            _watcher.Error += (_, e) => LogWebConfigurationWatchFailed(_path, e.GetException());
            _watcher.EnableRaisingEvents = true;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => _watcher?.Dispose();

    // Raised on a thread-pool thread, where an exception would end the process
    void OnChanged(object sender, FileSystemEventArgs e)
    {
        try
        {
            settings.Reload();
        }
        catch (Exception ex)
        {
            LogWebConfigurationWatchFailed(_path, ex);
        }
    }

    #region Logging

    /// <summary>
    /// Logs that watching DSM's web configuration failed, so a moved DSM port waits for the next diagnostic run.
    /// </summary>
    [LoggerMessage(EventId = 2800008, Level = LogLevel.Warning, Message = "Watching DSM web configuration failed, a moved DSM port waits for the next diagnostic: {Path}")]
    private partial void LogWebConfigurationWatchFailed(string path, Exception? exception);

    #endregion
}
