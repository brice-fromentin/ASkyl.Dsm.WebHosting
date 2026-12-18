using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// Manages the application's directories and files.
/// </summary>
public sealed class FileManagerService(ILogger<ILogFileManagerService> logger, string rootPath = "") : IFileManagerService
{
    private readonly string _normalizedRootPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, rootPath));

    private static string SanitizePathSegment(string? name, string paramName, bool allowEmpty)
    {
        // The root itself
        if (allowEmpty && name?.Length == 0)
        {
            return String.Empty;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name, paramName);

        var sanitized = Path.GetFileName(name);

        if (sanitized.Length == 0)
        {
            throw new ArgumentException("Invalid value: contains only path separators", paramName);
        }

        return sanitized;
    }

    private static string SanitizeSubdirectoryPath(string? name, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name, paramName);

        // Prevent directory traversal
        var segments = name.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            if (segment.Equals("..", StringComparison.OrdinalIgnoreCase) || segment.Equals(".", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Invalid path segment '{segment}' in '{name}'", paramName);
            }
        }

        return name;
    }

    /// <inheritdoc/>
    public string GetDirectory(string name)
    {
        var sanitized = SanitizePathSegment(name, nameof(name), true);
        var path = Path.Combine(_normalizedRootPath, sanitized);

        logger.EnsuringDirectoryExists(path);
        Directory.CreateDirectory(path);

        return path;
    }

    /// <inheritdoc/>
    public void DeleteDirectory(string name)
    {
        var sanitized = SanitizeSubdirectoryPath(name, nameof(name));
        var path = Path.Combine(_normalizedRootPath, sanitized);

        if (Directory.Exists(path))
        {
            logger.DeletingDirectory(path);
            Directory.Delete(path, true);
        }
        else
        {
            logger.DirectoryNotFoundSkippingDeletion(path);
        }
    }

    /// <inheritdoc/>
    public string GetFullName(string directory, string file)
    {
        var sanitizedFile = SanitizePathSegment(file, nameof(file), false);
        var path = GetDirectory(directory);
        var fullPath = Path.Combine(path, sanitizedFile);

        logger.GettingFullPath(fullPath);
        return fullPath;
    }
}
