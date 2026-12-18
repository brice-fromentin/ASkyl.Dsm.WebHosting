using System.Diagnostics;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Threading;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tools.Runtime;

/// <summary>
/// Detects the installed .NET versions from <c>dotnet --info</c>, cached.
/// </summary>
public sealed partial class VersionsDetectorService(ILogger<ILogVersionsDetectorService> logger) : IVersionsDetectorService, ISemaphoreOwner
{
    #region ISemaphoreOwner Implementation

    public SemaphoreSlim Semaphore { get; } = new(1, 1);

    #endregion

    #region Fields

    private volatile List<FrameworkInfo> _cachedFrameworks = [];
    private bool _cacheInitialized = false;

    #endregion

    #region Regex Patterns

    [GeneratedRegex(@"^\s*(\d+\.\d+\.\d+(?:-[\w\.-]+)?)")]
    internal static partial Regex SdkVersionRegex();

    [GeneratedRegex(@"Microsoft\.AspNetCore\.App\s+(\d+\.\d+\.\d+(?:-[\w\.-]+)?)")]
    private static partial Regex AspNetCoreVersionRegex();

    [GeneratedRegex(@"Microsoft\.NETCore\.App\s+(\d+\.\d+\.\d+(?:-[\w\.-]+)?)")]
    private static partial Regex NetCoreVersionRegex();

    [GeneratedRegex(@"Version:\s*(\d+\.\d+\.\d+(?:-[\w\.-]+)?)")]
    private static partial Regex MainSdkVersionRegex();

    #endregion

    /// <inheritdoc/>
    public async Task<List<FrameworkInfo>> GetInstalledVersionsAsync()
    {
        if (Volatile.Read(ref _cacheInitialized))
        {
            return [.. _cachedFrameworks];  // A copy: callers must not modify the cache
        }

        using (await SemaphoreLock.AcquireAsync(this))
        {
            // Another caller may have filled the cache while this one waited
            if (Volatile.Read(ref _cacheInitialized))
            {
                return [.. _cachedFrameworks];
            }

            await RefreshCacheInternalAsync();
            Volatile.Write(ref _cacheInitialized, true);
            return [.. _cachedFrameworks];
        }
    }

    /// <inheritdoc/>
    public bool IsChannelInstalled(string channel, string frameworkType = DotNetFrameworkTypes.AspNetCore)
        => _cachedFrameworks.Any(x => x.Type == frameworkType && x.Version.StartsWith(channel + "."));

    /// <inheritdoc/>
    public bool IsVersionInstalled(string version, string frameworkType = DotNetFrameworkTypes.AspNetCore)
        => _cachedFrameworks.Any(x => x.Type == frameworkType && x.Version == version);

    /// <inheritdoc/>
    public async Task RefreshCacheAsync(CancellationToken cancellationToken = default)
    {
        using (await SemaphoreLock.AcquireAsync(this, cancellationToken: cancellationToken))
        {
            await RefreshCacheInternalAsync();

            // Initialized as a first read would: otherwise that read runs dotnet --info a second time
            Volatile.Write(ref _cacheInitialized, true);
        }
    }

    /// <summary>
    /// Refreshes the cache; the caller holds the semaphore.
    /// </summary>
    private async Task RefreshCacheInternalAsync()
    {
        List<FrameworkInfo>? newFrameworks = null;

        try
        {
            // From the application directory, where installs land; the working directory matched it only on the NAS
            var dotnetPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ApplicationConstants.RuntimesRootPath, WebSiteConstants.DotnetExecutable));

            if (!File.Exists(dotnetPath))
            {
                logger.DotnetExecutableNotFound(dotnetPath);
                return;
            }

            var output = await ExecuteProcessAndGetOutputAsync(dotnetPath, "--info", default);

            if (!String.IsNullOrEmpty(output))
            {
                newFrameworks = ParseDotnetInfo(output);
                logger.FrameworkCacheRefreshed(newFrameworks.Count);
            }
            else
            {
                logger.DotnetInfoEmptyOutput();
                return;  // Keeps the previous cache
            }
        }
        catch (Exception ex)
        {
            logger.FailedToRefreshFrameworkCache(ex);
            return;  // Keeps the previous cache
        }

        if (newFrameworks is not null)
        {
            _cachedFrameworks = newFrameworks;
        }
    }

    #region Process Management

    private async Task<string> ExecuteProcessAndGetOutputAsync(string fileName, string arguments, CancellationToken cancellationToken = default)
    {
        using var process = new Process();

        process.StartInfo.FileName = fileName;
        process.StartInfo.Arguments = arguments;
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.StartInfo.CreateNoWindow = true;

        process.Start();
        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        string? stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        if (!String.IsNullOrWhiteSpace(stderr))
        {
            logger.DotnetInfoStderrWarning(stderr!.Trim());
        }

        return process.ExitCode == 0 ? output : String.Empty;
    }

    #endregion

    #region Output Parsing

    public List<FrameworkInfo> ParseDotnetInfo(string output)
    {
        List<FrameworkInfo> frameworks = [];
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        string? currentSection = null;

        foreach (var line in lines)
        {
            var trimmedLine = line.Trim();

            if (String.IsNullOrWhiteSpace(trimmedLine))
            {
                continue;
            }

            var detectedSection = DetectCurrentSection(trimmedLine);

            if (detectedSection is not null)
            {
                currentSection = detectedSection;
                continue;
            }

            if (currentSection is not null)
            {
                ParseVersionsInSection(frameworks, currentSection, trimmedLine);
            }
        }

        return [.. frameworks.OrderBy(f => GetFrameworkOrder(f.Type)).ThenBy(f => f.Version)];
    }

    internal string? DetectCurrentSection(string trimmedLine)
    {
        if (trimmedLine.StartsWith(DotnetInfoParserConstants.SdkSectionHeader))
        {
            return DotnetInfoParserConstants.FrameworkTypeSdk;
        }
        else if (trimmedLine.StartsWith(DotnetInfoParserConstants.RuntimeSectionHeader))
        {
            return DotnetInfoParserConstants.FrameworkTypeRuntime;
        }
        else if (trimmedLine.StartsWith(DotnetInfoParserConstants.MainSdkSectionHeader))
        {
            return DotnetInfoParserConstants.FrameworkTypeMainSdk;
        }

        return null;
    }

    internal void ParseVersionsInSection(List<FrameworkInfo> frameworks, string currentSection, string trimmedLine)
    {
        if (currentSection == DotnetInfoParserConstants.FrameworkTypeSdk)
        {
            // Format: "  9.0.300 [/usr/local/share/dotnet/sdk]"
            TryAddFrameworkFromRegex(frameworks, SdkVersionRegex(), trimmedLine, DotnetInfoParserConstants.FrameworkTypeSdk);
        }
        else if (currentSection == DotnetInfoParserConstants.FrameworkTypeRuntime)
        {
            // Format: "  Microsoft.AspNetCore.App 9.0.5 [/usr/local/share/dotnet/shared/Microsoft.AspNetCore.App]"
            if (trimmedLine.Contains(DotnetInfoParserConstants.AspNetCoreProductName))
            {
                TryAddFrameworkFromRegex(frameworks, AspNetCoreVersionRegex(), trimmedLine, DotnetInfoParserConstants.FrameworkTypeAspNetCore);
            }
            else if (trimmedLine.Contains(DotnetInfoParserConstants.NetCoreProductName))
            {
                TryAddFrameworkFromRegex(frameworks, NetCoreVersionRegex(), trimmedLine, DotnetInfoParserConstants.FrameworkTypeRuntime);
            }
        }
        else if (currentSection == DotnetInfoParserConstants.FrameworkTypeMainSdk)
        {
            // Format: " Version:           9.0.301"
            if (trimmedLine.StartsWith(DotnetInfoParserConstants.VersionLinePrefix))
            {
                TryAddFrameworkFromRegex(frameworks, MainSdkVersionRegex(), trimmedLine, DotnetInfoParserConstants.FrameworkTypeMainSdk);
            }
        }
    }

    #endregion

    #region Framework Management

    internal void TryAddFrameworkFromRegex(List<FrameworkInfo> frameworks, Regex regex, string trimmedLine, string frameworkType)
    {
        var match = regex.Match(trimmedLine);

        if (match.Success)
        {
            var version = match.Groups[1].Value;
            AddFrameworkIfNotExists(frameworks, frameworkType, version);
        }
    }

    private void AddFrameworkIfNotExists(List<FrameworkInfo> frameworks, string type, string version)
    {
        if (!frameworks.Any(f => f.Type == type && f.Version == version))
        {
            frameworks.Add(new FrameworkInfo
            {
                Type = type,
                Version = version
            });
        }
    }

    #endregion

    #region Utilities

    private int GetFrameworkOrder(string frameworkType)
    {
        return frameworkType switch
        {
            DotnetInfoParserConstants.FrameworkTypeMainSdk => 1,
            DotnetInfoParserConstants.FrameworkTypeSdk => 2,
            DotnetInfoParserConstants.FrameworkTypeRuntime => 3,
            DotnetInfoParserConstants.FrameworkTypeAspNetCore => 4,
            _ => 5
        };
    }

    #endregion
}
