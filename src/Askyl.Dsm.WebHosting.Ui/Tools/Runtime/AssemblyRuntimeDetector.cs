using System.Text.Json;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;

namespace Askyl.Dsm.WebHosting.Tools.Runtime;

/// <summary>
/// Detects an assembly's .NET channel from the <c>*.runtimeconfig.json</c> next to it, which survives publishing where
/// trimming strips <c>TargetFrameworkAttribute</c>.
/// </summary>
public sealed partial class AssemblyRuntimeDetector(ILogger<AssemblyRuntimeDetector> logger, RuntimeService runtimeService) : IAssemblyRuntimeDetector
{
    #region Constants

    /// <summary>
    /// Far above a real one, a few hundred bytes.
    /// </summary>
    private const int RuntimeConfigMaxBytes = 256 * 1024;

    private const string RuntimeOptionsProperty = "runtimeOptions";

    private const string FrameworkProperty = "framework";

    private const string VersionProperty = "version";

    private const string RollForwardProperty = "rollForward";

    /// <summary>
    /// Overrides the runtimeconfig's rollForward, as .NET's host applies it; an empty value sets nothing.
    /// </summary>
    internal const string RollForwardVariable = "DOTNET_ROLL_FORWARD";

    #endregion

    #region Regex Patterns

    [GeneratedRegex(@"^net(\d+\.\d+)")]
    private static partial Regex NetVersionRegex();

    #endregion

    /// <inheritdoc/>
    public AssemblyRuntimeInfo? Detect(string assemblyPath, IReadOnlyDictionary<string, string> environment)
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

            var (frameworkVersion, rollForward) = ReadRuntimeConfig(runtimeConfigPath);

            if (frameworkVersion is null)
            {
                LogCouldNotDetectFramework(assemblyPath);
                return null;
            }

            var channel = ExtractChannelFromVersion(frameworkVersion);

            LogDetectedFramework(channel, assemblyPath);

            var rollForwardSet = environment.GetValueOrDefault(RollForwardVariable);
            var isCompatible = runtimeService.CanRun(frameworkVersion, String.IsNullOrEmpty(rollForwardSet) ? rollForward : rollForwardSet);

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

    /// <summary>
    /// The framework version the runtimeconfig asks for, else its target framework's channel, and the roll-forward policy
    /// it declares, which decides what else can run it.
    /// </summary>
    private static (string? Version, string? RollForward) ReadRuntimeConfig(string runtimeConfigPath)
    {
        // Written by the site if it likes, and read here while the package starts
        var json = SiteFile.ReadAllTextAsync(runtimeConfigPath, RuntimeConfigMaxBytes).GetAwaiter().GetResult();

        using var doc = JsonDocument.Parse(json);

        var runtimeOptions = doc.RootElement.GetProperty(RuntimeOptionsProperty);
        var rollForward = runtimeOptions.TryGetProperty(RollForwardProperty, out var rollForwardProp) ? rollForwardProp.GetString() : null;

        if (runtimeOptions.TryGetProperty(FrameworkProperty, out var frameworkProp) &&
            frameworkProp.TryGetProperty(VersionProperty, out var versionProp))
        {
            return (versionProp.GetString(), rollForward);
        }

        return (ExtractChannelFromTfm(runtimeOptions), rollForward);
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
