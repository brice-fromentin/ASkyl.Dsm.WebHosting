using System.Diagnostics;
using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Constants.DSM.FileStation;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.Acl;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.FileStation;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.Acl;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.FileStation;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.Acl;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.FileStation;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Server-side IFileSystemService over DSM's FileStation and ACL APIs.
/// </summary>
public partial class FileSystemService(IDsmSession dsmSession, ILogger<FileSystemService> logger, ILocalizer localizer) : Data.Contracts.IFileSystemService
{
    #region Constants

    internal const string AclPermissionTypeAllow = "allow";

    internal const string AclOwnerTypeGroup = "group";

    /// <summary>
    /// DSM's web services group, which the package's account belongs to.
    /// </summary>
    internal const string AclOwnerNameHttp = "http";

    /// <summary>
    /// The <c>type</c> of a <c>get</c> that returns explicit and inherited entries alike.
    /// </summary>
    private const string AclGetTypeAll = "all";

    /// <summary>
    /// The <c>level</c> of an entry set on the path itself; inherited entries count the folders above.
    /// </summary>
    private const int AclExplicitLevel = 0;

    /// <summary>
    /// Between two <c>status</c> calls on a <c>set</c> task; DSM finished in 0.2 s on the Virtual DSM.
    /// </summary>
    private const int AclTaskPollIntervalMilliseconds = 200;

    /// <summary>
    /// How long a <c>set</c> task may run before the grant is reported as failed.
    /// </summary>
    private const int AclTaskTimeoutSeconds = 10;

    private const string AdditionalPathSizeTimeFields = "[\"real_path\", \"size\", \"time\"]";

    private const string PatternAll = "*";

    private const string PatternDllsExes = "*.dll,*.exe";

    private const string SortByName = "name";

    private const string SortDirectionAsc = "asc";

    private const string TypeAll = "all";

    private const string TypeDirectory = "dir";

    private const string TypeFile = "file";

    private const string PathTraversalLiteral = "..";

    private const string PathTraversalEncodedDot = "%2e";

    private const string PathTraversalEncodedSlash = "%2f";

    /// <summary>
    /// Decodes to %2e, then '.', through ASP.NET Core's URL decoding.
    /// </summary>
    private const string PathTraversalDoubleEncodedDot = "%252e";

    /// <summary>
    /// Decodes to %2f, then '/', through ASP.NET Core's URL decoding.
    /// </summary>
    private const string PathTraversalDoubleEncodedSlash = "%252f";

    private static readonly CoreAclRule HttpTraverseRule = new()
    {
        OwnerType = AclOwnerTypeGroup,
        OwnerName = AclOwnerNameHttp,
        PermissionType = AclPermissionTypeAllow,
        Permission = new() { ExeFile = true },
        Inherit = new() { ThisFolder = true }
    };

    private static readonly CoreAclRule HttpReadRule = HttpTraverseRule with
    {
        Permission = new() { ReadData = true, ExeFile = true, ReadAttr = true, ReadExtAttr = true, ReadPerm = true },
        Inherit = new() { ThisFolder = true, ChildFiles = true, ChildFolders = true, AllDescendants = true }
    };

    #endregion

    public async Task<ApiResult<List<FsEntry>>> GetSharedFoldersAsync(CancellationToken cancellationToken = default)
    {
        LogRetrievingSharedFolders();

        try
        {
            var sharedFolders = await ExecuteFileStationListShareAsync(cancellationToken);

            LogRetrievedSharedFolders(sharedFolders.Count);

            return ApiResult<List<FsEntry>>.CreateSuccess([.. sharedFolders.Select(CreateFsEntry)]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogErrorRetrievingSharedFolders(ex);
            return ApiResult<List<FsEntry>>.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    public async Task<ApiResult<List<FsEntry>>> GetDirectoryContentsAsync(string path, bool directoryOnly, CancellationToken cancellationToken = default)
    {
        if (!IsPathValid(path))
        {
            LogPathValidationFailed(path);
            return ApiResult<List<FsEntry>>.CreateFailure(localizer[LK.Validation.PathTraversalDetected]);
        }

        LogRetrievingDirectoryContents(path, directoryOnly);

        try
        {
            if (directoryOnly)
            {
                var directoryFiles = await ExecuteFileStationListAsync(path, PatternAll, TypeDirectory, cancellationToken);

                LogRetrievedDirectories(directoryFiles.Count, path);

                return ApiResult<List<FsEntry>>.CreateSuccess([.. directoryFiles.Select(CreateFsEntry)]);
            }

            // Two listings in parallel: directories and files take different patterns
            var dirsTask = ExecuteFileStationListAsync(path, PatternAll, TypeDirectory, cancellationToken);
            var filesTask = ExecuteFileStationListAsync(path, PatternDllsExes, TypeFile, cancellationToken);

            var allResults = await Task.WhenAll(dirsTask, filesTask);
            var directories = allResults[0];
            var files = allResults[1];

            List<FsEntry> allContents = [.. directories.Concat(files).Select(CreateFsEntry)];

            LogRetrievedDirectoriesAndFiles(directories.Count, files.Count, path);

            return ApiResult<List<FsEntry>>.CreateSuccess(allContents);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogErrorRetrievingDirectory(ex, path);
            return ApiResult<List<FsEntry>>.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    public async Task<ApiResult> GrantSiteAccessAsync(SiteAccessRequest request, CancellationToken cancellationToken = default)
    {
        var paths = GetSiteFolderPaths(request);

        if (paths is null)
        {
            LogPathValidationFailed(request.ApplicationPath);
            return ApiResult.CreateFailure(localizer[LK.Validation.PathTraversalDetected]);
        }

        try
        {
            // Every folder is read before any is written, so a refusal leaves them all as they were
            var (folders, refusal) = await ReadSiteFolderAclsAsync(paths, cancellationToken);

            if (refusal is not null)
            {
                return ApiResult.CreateFailure(localizer[refusal, request.ApplicationPath]);
            }

            if (!await GrantSiteFoldersAsync(folders, cancellationToken))
            {
                return ApiResult.CreateFailure(localizer[LK.Error.SiteAccessGrantFailed, request.ApplicationPath]);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogSiteAccessGrantError(ex, request.ApplicationPath);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteAccessGrantFailed, request.ApplicationPath]);
        }

        return ApiResult.CreateSuccess();
    }

    /// <summary>
    /// One folder of a site's path, with the ACL read from DSM before any folder is written.
    /// </summary>
    private sealed record SiteFolder(string RealPath, string SharePath, CoreAclGetData Acl);

    /// <summary>
    /// The folders a grant covers, the shared folder first and the site's own folder last, or null for paths it cannot
    /// trust or cover narrowly.
    /// </summary>
    private static List<(string RealPath, string SharePath)>? GetSiteFolderPaths(SiteAccessRequest request)
    {
        var applicationPath = request.ApplicationPath;
        var realPath = request.ApplicationRealPath;

        // Both come from the browser: the share path must be the real path's own tail, so only the volume differs
        if (!IsPathValid(applicationPath) || !IsPathValid(realPath)
            || applicationPath[0] != FileStationDefaults.PathSeparator || !realPath.EndsWith(applicationPath, StringComparison.Ordinal))
        {
            return null;
        }

        var volume = realPath[..^applicationPath.Length];
        var folders = applicationPath.Split(FileStationDefaults.PathSeparator, StringSplitOptions.RemoveEmptyEntries)[..^1];

        // A dll at the share's root would get Read on the share itself, opening every file in it
        if (folders.Length < 2)
        {
            return null;
        }

        return [.. Enumerable.Range(1, folders.Length)
            .Select(depth => FileStationDefaults.PathSeparator + String.Join(FileStationDefaults.PathSeparator, folders[..depth]))
            .Select(sharePath => (volume + sharePath, sharePath))];
    }

    /// <summary>
    /// Reads every folder's ACL, and names the refusal (a resource key) as soon as one folder cannot take the grant.
    /// </summary>
    private async Task<(List<SiteFolder> Folders, string? Refusal)> ReadSiteFolderAclsAsync(List<(string RealPath, string SharePath)> paths, CancellationToken cancellationToken)
    {
        List<SiteFolder> folders = [];

        foreach (var (realPath, sharePath) in paths)
        {
            var current = await dsmSession.ExecuteAsync<CoreAclGetResponse>(new CoreAclGetParameters(new() { FilePath = realPath, Type = AclGetTypeAll, IncludeNonameRules = true }), cancellationToken);

            if (current?.Success != true || current.Data is null)
            {
                LogSiteAccessRefused(sharePath, ApiConstants.MethodGet, current?.Error?.Code);
                return ([], LK.Error.SiteAccessGrantFailed);
            }

            // Writing an ACL on Linux permissions converts the folder (measured: root's ownership came back as the
            // admin's) while its files keep their modes, so the dll would stay unreadable anyway
            if (!current.Data.IsAcl)
            {
                LogSiteFolderNotAcl(sharePath);
                return ([], LK.Error.SiteFolderNotAcl);
            }

            // set replaces every explicit entry, picked out by level, and sets inheritance from is_inherited: an
            // answer missing either would wipe the folder's own entries or cut it off from its parent
            if (current.Data.IsInherited is null || current.Data.Acl.Any(r => r.Level is null))
            {
                LogAclAnswerIncomplete(sharePath);
                return ([], LK.Error.SiteAccessGrantFailed);
            }

            folders.Add(new(realPath, sharePath, current.Data));
        }

        return (folders, null);
    }

    /// <summary>
    /// Writes the grant folder by folder, the shared folder first: passage on each, Read on the site's own folder.
    /// </summary>
    private async Task<bool> GrantSiteFoldersAsync(List<SiteFolder> folders, CancellationToken cancellationToken)
    {
        for (var i = 0; i < folders.Count; i++)
        {
            if (!await GrantHttpAccessAsync(folders[i], i == folders.Count - 1, cancellationToken))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Adds one http entry to a folder the way DSM's own permission editor does: send every explicit entry of the ACL
    /// just read back with the new one (<c>set</c> replaces them all), then wait for the task DSM answers with.
    /// </summary>
    private async Task<bool> GrantHttpAccessAsync(SiteFolder folder, bool isSiteFolder, CancellationToken cancellationToken)
    {
        var (realPath, sharePath, current) = folder;
        List<CoreAclRule> explicitRules = [.. current.Acl.Where(r => r.Level == AclExplicitLevel).Select(r => r with { Level = null })];
        var httpRule = explicitRules.FirstOrDefault(r => r.OwnerType == AclOwnerTypeGroup && r.OwnerName == AclOwnerNameHttp);

        // An http entry someone set is theirs: replacing it could take away what they gave, or lift what they denied.
        // The exception is this method's own passage-only entry, on a folder that now holds a site and needs Read
        var ownPassage = httpRule is not null && httpRule.PermissionType == HttpTraverseRule.PermissionType
            && httpRule.Permission == HttpTraverseRule.Permission && httpRule.Inherit == HttpTraverseRule.Inherit;

        if (httpRule is not null && !(isSiteFolder && ownPassage))
        {
            LogSiteAccessLeftAlone(sharePath);
            return true;
        }

        var aclSet = new CoreAclSet
        {
            FilePath = realPath,
            Files = realPath,
            DirPaths = sharePath,
            ChangeAcl = true,
            Inherited = current.IsInherited == true,
            AclRecur = false,
            Rules = [.. explicitRules.Where(r => !ReferenceEquals(r, httpRule)), isSiteFolder ? HttpReadRule : HttpTraverseRule]
        };

        var response = await dsmSession.ExecuteAsync<CoreAclSetResponse>(new CoreAclSetParameters(aclSet), cancellationToken);

        if (response?.Success != true || String.IsNullOrEmpty(response.Data?.TaskId))
        {
            LogSiteAccessRefused(sharePath, ApiConstants.MethodSet, response?.Error?.Code);
            return false;
        }

        if (!await WaitForAclTaskAsync(response.Data.TaskId, cancellationToken))
        {
            LogAclTaskTimedOut(sharePath, AclTaskTimeoutSeconds);
            return false;
        }

        LogSiteAccessGranted(sharePath, isSiteFolder);
        return true;
    }

    /// <summary>
    /// Polls a <c>set</c> task until DSM reports it finished, then releases it as DSM's editor does.
    /// </summary>
    private async Task<bool> WaitForAclTaskAsync(string taskId, CancellationToken cancellationToken)
    {
        var task = new CoreAclTask { TaskId = taskId };
        var started = Stopwatch.GetTimestamp();
        var finished = false;

        while (!finished && Stopwatch.GetElapsedTime(started).TotalSeconds < AclTaskTimeoutSeconds)
        {
            var status = await dsmSession.ExecuteAsync<CoreAclStatusResponse>(new CoreAclStatusParameters(task), cancellationToken);
            finished = status?.Data?.Finished == true;

            if (!finished)
            {
                await Task.Delay(AclTaskPollIntervalMilliseconds, cancellationToken);
            }
        }

        try
        {
            await dsmSession.ExecuteAsync<ApiResponseBase<object>>(new CoreAclStopParameters(task), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Releasing the task is housekeeping: the ACL is already applied, or never will be
            LogAclTaskReleaseFailed(ex, taskId);
        }

        return finished;
    }

    private async Task<List<FileStationShare>> ExecuteFileStationListShareAsync(CancellationToken cancellationToken)
    {
        var entry = new FileStationListShare
        {
            Additional = AdditionalPathSizeTimeFields,
            SortBy = SortByName,
            SortDirection = SortDirectionAsc
        };

        var parameters = new FileStationListShareParameters(entry);

        var response = await dsmSession.ExecuteAsync<FileStationListShareResponse>(parameters, cancellationToken);

        if (response?.Success != true || response.Data?.Shares is null)
        {
            throw new InvalidOperationException($"FileStation list share operation failed: Success={response?.Success}, ErrorCode={response?.Error?.Code}");
        }

        return response.Data.Shares;
    }

    private async Task<List<FileStationFile>> ExecuteFileStationListAsync(string path, string pattern, string fileType, CancellationToken cancellationToken)
    {
        var entry = new FileStationList
        {
            FolderPath = path,
            Additional = AdditionalPathSizeTimeFields,
            SortBy = SortByName,
            SortDirection = SortDirectionAsc,
            Pattern = !String.IsNullOrEmpty(pattern) ? pattern : PatternAll,
            FileType = !String.IsNullOrEmpty(fileType) ? fileType : TypeAll
        };

        var parameters = new FileStationListParameters(entry);

        var response = await dsmSession.ExecuteAsync<FileStationListResponse>(parameters, cancellationToken);

        if (response?.Success != true || response.Data?.Files is null)
        {
            throw new InvalidOperationException($"Failed to retrieve directory contents for {path}: Success={response?.Success}, ErrorCode={response?.Error?.Code}");
        }

        return response.Data.Files;
    }

    /// <summary>
    /// Additional is always populated: every listing requests AdditionalPathSizeTimeFields.
    /// </summary>
    private static FsEntry CreateFsEntry(FileStationFile file)
        => new(file.Path, file.Name, file.IsDirectory, file.Additional!.RealPath!, Size: file.IsDirectory ? null : file.Additional!.Size!, Modified: DateTimeOffset.FromUnixTimeSeconds(file.Additional!.Time!.ModifyTime!.Value).LocalDateTime);

    /// <summary>
    /// Additional is always populated: every listing requests AdditionalPathSizeTimeFields.
    /// </summary>
    private static FsEntry CreateFsEntry(FileStationShare share)
        => new(share.Path, share.Name, share.IsDirectory, share.Additional!.RealPath!, Size: null, Modified: DateTimeOffset.FromUnixTimeSeconds(share.Additional!.Time!.ModifyTime!.Value).LocalDateTime);

    /// <summary>
    /// Validates a DSM virtual path to prevent path traversal attacks.
    /// </summary>
    private static bool IsPathValid(string path)
    {
        if (String.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (path.Contains(PathTraversalLiteral))
        {
            return false;
        }

        var lowerPath = path.ToLowerInvariant();

        if (lowerPath.Contains(PathTraversalEncodedDot) || lowerPath.Contains(PathTraversalEncodedSlash))
        {
            return false;
        }

        if (lowerPath.Contains(PathTraversalDoubleEncodedDot) || lowerPath.Contains(PathTraversalDoubleEncodedSlash))
        {
            return false;
        }

        return true;
    }

    #region Logging

    /// <summary>
    /// Logs retrieval of shared folders from DSM FileStation API.
    /// </summary>
    [LoggerMessage(EventId = 1100001, Level = LogLevel.Debug, Message = "Retrieving shared folders from DSM FileStation API")]
    private partial void LogRetrievingSharedFolders();

    /// <summary>
    /// Logs the count of shared folders retrieved.
    /// </summary>
    [LoggerMessage(EventId = 1100002, Level = LogLevel.Information, Message = "Retrieved {Count} shared folders")]
    private partial void LogRetrievedSharedFolders(int count);

    /// <summary>
    /// Logs an error during shared folder retrieval.
    /// </summary>
    [LoggerMessage(EventId = 1100003, Level = LogLevel.Error, Message = "Error retrieving shared folders")]
    private partial void LogErrorRetrievingSharedFolders(Exception ex);

    /// <summary>
    /// Logs retrieval of directory contents.
    /// </summary>
    [LoggerMessage(EventId = 1100004, Level = LogLevel.Debug, Message = "Retrieving directory contents for path: {Path}, DirectoryOnly: {DirectoryOnly}")]
    private partial void LogRetrievingDirectoryContents(string path, bool directoryOnly);

    /// <summary>
    /// Logs the count of directories retrieved from a path.
    /// </summary>
    [LoggerMessage(EventId = 1100005, Level = LogLevel.Debug, Message = "Retrieved {DirectoryCount} directories from {Path}")]
    private partial void LogRetrievedDirectories(int directoryCount, string path);

    /// <summary>
    /// Logs the count of directories and files retrieved from a path.
    /// </summary>
    [LoggerMessage(EventId = 1100006, Level = LogLevel.Debug, Message = "Retrieved {DirectoryCount} directories and {FileCount} files from {Path}")]
    private partial void LogRetrievedDirectoriesAndFiles(int directoryCount, int fileCount, string path);

    /// <summary>
    /// Logs an error during directory retrieval.
    /// </summary>
    [LoggerMessage(EventId = 1100007, Level = LogLevel.Error, Message = "Error retrieving directory contents for {Path}")]
    private partial void LogErrorRetrievingDirectory(Exception ex, string path);

    /// <summary>
    /// Logs path validation failure.
    /// </summary>
    [LoggerMessage(EventId = 1100009, Level = LogLevel.Warning, Message = "Path validation failed: {Path}")]
    private partial void LogPathValidationFailed(string path);

    /// <summary>
    /// Logs the http group given access to one folder of a site's path.
    /// </summary>
    [LoggerMessage(EventId = 1100013, Level = LogLevel.Information, Message = "http group given access to {SharePath} (Read: {Read}; passage only otherwise)")]
    private partial void LogSiteAccessGranted(string sharePath, bool read);

    /// <summary>
    /// Logs a folder left as it is because it already holds an explicit http entry.
    /// </summary>
    [LoggerMessage(EventId = 1100014, Level = LogLevel.Information, Message = "{SharePath} already holds an explicit http entry, left as it is")]
    private partial void LogSiteAccessLeftAlone(string sharePath);

    /// <summary>
    /// Logs DSM refusing one step of a grant.
    /// </summary>
    [LoggerMessage(EventId = 1100015, Level = LogLevel.Error, Message = "DSM refused the ACL {Step} on {SharePath}: error code {ErrorCode}")]
    private partial void LogSiteAccessRefused(string sharePath, string step, int? errorCode);

    /// <summary>
    /// Logs an ACL task DSM did not finish in time.
    /// </summary>
    [LoggerMessage(EventId = 1100016, Level = LogLevel.Error, Message = "DSM's ACL task on {SharePath} did not finish within {Seconds} s")]
    private partial void LogAclTaskTimedOut(string sharePath, int seconds);

    /// <summary>
    /// Logs an ACL task that could not be released once over.
    /// </summary>
    [LoggerMessage(EventId = 1100017, Level = LogLevel.Debug, Message = "Could not release DSM's ACL task {TaskId}")]
    private partial void LogAclTaskReleaseFailed(Exception ex, string taskId);

    /// <summary>
    /// Logs a grant that failed on an exception.
    /// </summary>
    [LoggerMessage(EventId = 1100018, Level = LogLevel.Error, Message = "Granting the http group access for {ApplicationPath} failed")]
    private partial void LogSiteAccessGrantError(Exception ex, string applicationPath);

    /// <summary>
    /// Logs a grant refused because a folder of the path uses Linux permissions instead of an ACL.
    /// </summary>
    [LoggerMessage(EventId = 1100019, Level = LogLevel.Warning, Message = "{SharePath} uses Linux permissions, which the grant does not convert: nothing changed")]
    private partial void LogSiteFolderNotAcl(string sharePath);

    /// <summary>
    /// Logs a grant refused because DSM's ACL answer lacks a field the rewrite depends on.
    /// </summary>
    [LoggerMessage(EventId = 1100020, Level = LogLevel.Error, Message = "DSM's ACL answer for {SharePath} lacks an entry level or the inheritance flag: nothing changed")]
    private partial void LogAclAnswerIncomplete(string sharePath);

    #endregion
}
