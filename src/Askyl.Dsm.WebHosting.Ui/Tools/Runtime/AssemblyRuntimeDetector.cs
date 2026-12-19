using System.Text.Json;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Services;

namespace Askyl.Dsm.WebHosting.Tools.Runtime;

/// <summary>
/// Detects an assembly's .NET channel from the <c>*.runtimeconfig.json</c> next to it, which survives publishing where
/// trimming strips <c>TargetFrameworkAttribute</c>.
/// </summary>
public sealed partial class AssemblyRuntimeDetector(ILogger<AssemblyRuntimeDetector> logger, RuntimeService runtimeService) : IAssemblyRuntimeDetector
{
    #region Regex Patterns

    [GeneratedRegex(@"^net(\d+\.\d+)")]
    private static partial Regex NetVersionRegex();

    #endregion

    /// <inheritdoc/>
    public AssemblyRuntimeInfo? Detect(string assemblyPath)
    {
        try
        {
            var runtimeConfigPath = FindRuntimeConfigPath(assemblyPath);

            if (runtimeConfigPath is null)
            {
                LogNoRuntimeConfigFile(assemblyPath);
                LogCouldNotDetectFramework(assemblyPath);
                return null;
            }

            var frameworkVersion = ExtractFrameworkVersion(runtimeConfigPath);

            if (frameworkVersion is null)
            {
                LogCouldNotDetectFramework(assemblyPath);
                return null;
            }

            var channel = ExtractChannelFromVersion(frameworkVersion);

            LogDetectedFramework(channel, assemblyPath);

            var isCompatible = runtimeService.IsChannelInstalled(channel);

            if (!isCompatible)
            {
                LogFrameworkNotInstalled(assemblyPath, channel);
            }

            return new AssemblyRuntimeInfo(channel, isCompatible);
        }
        catch (Exception ex)
        {
            LogFailedToReadAssembly(assemblyPath, ex);
            return null;
        }
    }

    private static string? FindRuntimeConfigPath(string assemblyPath)
    {
        var configPath = Path.ChangeExtension(assemblyPath, ".runtimeconfig.json");

        return File.Exists(configPath) ? configPath : null;
    }

    /// <summary>
    /// Reduces a version such as <c>10.0.8</c> to its channel, <c>10.0</c>.
    /// </summary>
    private static string ExtractChannelFromVersion(string version)
    {
        var parts = version.Split('.');

        return parts.Length >= 2 ? $"{parts[0]}.{parts[1]}" : version;
    }

    private static string? ExtractFrameworkVersion(string runtimeConfigPath)
    {
        var json = File.ReadAllText(runtimeConfigPath);

        using var doc = JsonDocument.Parse(json);

        var runtimeOptions = doc.RootElement.GetProperty("runtimeOptions");

        if (runtimeOptions.TryGetProperty("framework", out var frameworkProp) &&
            frameworkProp.TryGetProperty("version", out var versionProp))
        {
            return versionProp.GetString();
        }

        return ExtractChannelFromTfm(runtimeOptions);
    }

    private static string? ExtractChannelFromTfm(JsonElement runtimeOptions)
    {
        var tfm = runtimeOptions.GetProperty("tfm").GetString();

        if (tfm is null)
        {
            return null;
        }

        var match = NetVersionRegex().Match(tfm);

        if (!match.Success)
        {
            return null;
        }

        return match.Groups[1].Value;
    }

    #region Logging

    /// <summary>
    /// Logs successful framework detection from assembly.
    /// </summary>
    [LoggerMessage(EventId = 2250001, Level = LogLevel.Debug, Message = "Detected framework {Channel} for assembly {AssemblyPath}")]
    private partial void LogDetectedFramework(string channel, string assemblyPath);

    /// <summary>
    /// Logs that the assembly is not compatible with installed runtimes.
    /// </summary>
    [LoggerMessage(EventId = 2250002, Level = LogLevel.Warning, Message = "Assembly {AssemblyPath} requires .NET {Channel} which is not installed")]
    private partial void LogFrameworkNotInstalled(string assemblyPath, string channel);

    /// <summary>
    /// Logs that the assembly is not a .NET assembly or the target framework could not be determined.
    /// </summary>
    [LoggerMessage(EventId = 2250003, Level = LogLevel.Warning, Message = "Could not detect target framework for assembly {AssemblyPath}")]
    private partial void LogCouldNotDetectFramework(string assemblyPath);

    /// <summary>
    /// Logs that the assembly file could not be read.
    /// </summary>
    [LoggerMessage(EventId = 2250004, Level = LogLevel.Error, Message = "Failed to read assembly {AssemblyPath}")]
    private partial void LogFailedToReadAssembly(string assemblyPath, Exception ex);

    /// <summary>
    /// Logs that no *.runtimeconfig.json was found in the assembly directory.
    /// </summary>
    [LoggerMessage(EventId = 2250005, Level = LogLevel.Debug, Message = "No *.runtimeconfig.json found in directory for assembly {AssemblyPath}")]
    private partial void LogNoRuntimeConfigFile(string assemblyPath);

    #endregion
}
