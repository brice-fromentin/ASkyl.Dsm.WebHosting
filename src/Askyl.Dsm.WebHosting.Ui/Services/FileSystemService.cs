using System.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.FileStation;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Acl;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.FileStation;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Acl;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.FileStation;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.Acl;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.FileStation;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Server-side IFileSystemService over DSM's FileStation and ACL APIs.
/// </summary>
public partial class FileSystemService(IDsmSession dsmSession, ILogger<FileSystemService> logger, ILocalizer localizer) : Data.Contracts.IFileSystemService
{
    #region Constants

    internal const string AclPermissionTypeAllow = "allow";

    internal const string AclPermissionTypeDeny = "deny";

    internal const string AclOwnerTypeUser = "user";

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

    /// <summary>
    /// DSM's answer to <c>get</c> for a path that is not there.
    /// </summary>
    private const int AclPathMissing = 6200;

    private const string AdditionalPathSizeTimeFields = "[\"real_path\", \"size\", \"time\"]";

    private const string PatternAll = "*";

    private const string PatternDllsExes = "*.dll,*.exe";

    private const string SortByName = "name";

    private const string SortDirectionAsc = "asc";

    private const string TypeAll = "all";

    private const string TypeDirectory = "dir";

    private const string TypeFile = "file";

    private const string PathTraversalLiteral = "..";

    private static readonly CoreAclInherit ThisFolderOnly = new() { ThisFolder = true };

    private static readonly CoreAclInherit ThisFolderAndBelow = new() { ThisFolder = true, ChildFiles = true, ChildFolders = true, AllDescendants = true };

    /// <summary>
    /// Passing through a folder, without listing it.
    /// </summary>
    private static readonly CoreAclPermission Passage = new() { ExeFile = true };

    private static readonly CoreAclPermission Read = new() { ReadData = true, ExeFile = true, ReadAttr = true, ReadExtAttr = true, ReadPerm = true };

    /// <summary>
    /// Everything but passage, which leads to the site's own folder, and changing permissions, which no one but an
    /// administrator gets there.
    /// </summary>
    private static readonly CoreAclPermission ReadAndWrite = new()
    {
        ReadData = true,
        WriteData = true,
        AppendData = true,
        Delete = true,
        DeleteSub = true,
        ReadAttr = true,
        WriteAttr = true,
        ReadExtAttr = true,
        WriteExtAttr = true
    };

    /// <summary>
    /// The site's own folder: logs and data files go there as well as reads.
    /// </summary>
    private static readonly CoreAclPermission OwnFolder = ReadAndWrite with { ExeFile = true, ReadPerm = true };

    #endregion

    public async Task<ApiResult<List<FsEntry>>> GetSharedFoldersAsync(CancellationToken cancellationToken = default)
    {
        LogRetrievingSharedFolders();

        try
        {
            var sharedFolders = await ExecuteFileStationListShareAsync(cancellationToken);

            LogRetrievedSharedFolders(sharedFolders.Count);

            return ApiResult<List<FsEntry>>.CreateSuccess([.. sharedFolders.Select(CreateFsEntry).OfType<FsEntry>()]);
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

                return ApiResult<List<FsEntry>>.CreateSuccess([.. directoryFiles.Select(CreateFsEntry).OfType<FsEntry>()]);
            }

            // Two listings in parallel: directories and files take different patterns
            var dirsTask = ExecuteFileStationListAsync(path, PatternAll, TypeDirectory, cancellationToken);
            var filesTask = ExecuteFileStationListAsync(path, PatternDllsExes, TypeFile, cancellationToken);

            var allResults = await Task.WhenAll(dirsTask, filesTask);
            var directories = allResults[0];
            var files = allResults[1];

            List<FsEntry> allContents = [.. directories.Concat(files).Select(CreateFsEntry).OfType<FsEntry>()];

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
            return ApiResult.CreateFailure(localizer[LK.Error.SiteFolderUnsuitable, request.ApplicationPath]);
        }

        try
        {
            // Every folder is read before any is written, so a refusal leaves them all as they were
            var (folders, refusal) = await ReadSiteFolderAclsAsync(paths, cancellationToken);

            if (refusal is not null)
            {
                return ApiResult.CreateFailure(localizer[refusal, request.ApplicationPath]);
            }

            for (var depth = 0; depth < folders.Count; depth++)
            {
                if (!await WriteAclAsync(folders[depth], rules => [.. RulesFor(request.Account, depth, folders.Count), .. WithoutOwn(rules, request.Account, depth == folders.Count - 1)], cancellationToken))
                {
                    return ApiResult.CreateFailure(localizer[LK.Error.SiteAccessGrantFailed, request.ApplicationPath]);
                }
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

        LogSiteAccessGranted(request.Account, request.ApplicationPath);
        return ApiResult.CreateSuccess();
    }

    public async Task<bool> RevokeSiteAccessAsync(SiteAccessRequest request, CancellationToken cancellationToken = default)
    {
        var revoked = true;
        var paths = GetSiteFolderPaths(request) ?? [];

        for (var depth = 0; depth < paths.Count; depth++)
        {
            var (realPath, sharePath) = paths[depth];
            var current = await dsmSession.ExecuteAsync<CoreAclGetResponse>(new CoreAclGetParameters(new() { FilePath = realPath, Type = AclGetTypeAll, IncludeNonameRules = true }), cancellationToken);

            // A folder deleted since, or no longer under DSM's permissions, has nothing left to take back
            if (current?.Data is not { IsAcl: true, IsInherited: not null } acl || acl.Acl.Any(rule => rule.Level is null))
            {
                LogSiteAccessNotRevoked(sharePath, current?.Error?.Code);
                revoked &= current is { Data.IsAcl: false } or { Error.Code: AclPathMissing };
                continue;
            }

            revoked &= await WriteAclAsync(new(realPath, sharePath, acl), rules => [.. WithoutOwn(rules, request.Account, depth == paths.Count - 1)], cancellationToken);
        }

        return revoked;
    }

    /// <summary>
    /// The entries a site needs on one folder of its path. The refusal at the share's root is inherited by all it holds,
    /// files added later included; the site's own folder wins over it, its entry being set there. A refusal goes first, as
    /// DSM orders them.
    /// </summary>
    private static List<CoreAclRule> RulesFor(string account, int depth, int folderCount)
    {
        if (depth == folderCount - 1)
        {
            return [Rule(account, OwnFolder, ThisFolderAndBelow), Rule(Environment.UserName, Read, ThisFolderAndBelow)];
        }

        List<CoreAclRule> passages = [Rule(account, Passage, ThisFolderOnly), Rule(Environment.UserName, Passage, ThisFolderOnly)];

        return depth == 0 ? [Rule(account, ReadAndWrite, ThisFolderAndBelow) with { PermissionType = AclPermissionTypeDeny }, .. passages] : passages;
    }

    private static CoreAclRule Rule(string account, CoreAclPermission permission, CoreAclInherit inherit)
        => new() { OwnerType = AclOwnerTypeUser, OwnerName = account, PermissionType = AclPermissionTypeAllow, Permission = permission, Inherit = inherit };

    /// <summary>
    /// The entries that are neither the site's nor, on its own folder, this package's. The package's passage through the
    /// folders above stays: other sites may need it.
    /// </summary>
    private static IEnumerable<CoreAclRule> WithoutOwn(IEnumerable<CoreAclRule> rules, string account, bool isSiteFolder)
        => rules.Where(rule => rule.OwnerType != AclOwnerTypeUser || (rule.OwnerName != account && !(isSiteFolder && rule.OwnerName == Environment.UserName)));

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

        // A site at the share's root would get the share itself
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
    /// Changes a folder's own entries the way DSM's permission editor does: every one of them is sent back (<c>set</c>
    /// replaces them all), then the task DSM answers with is waited for. Nothing is sent when nothing changes.
    /// </summary>
    private async Task<bool> WriteAclAsync(SiteFolder folder, Func<List<CoreAclRule>, List<CoreAclRule>> change, CancellationToken cancellationToken)
    {
        var (realPath, sharePath, current) = folder;
        List<CoreAclRule> before = [.. current.Acl.Where(rule => rule.Level == AclExplicitLevel).Select(rule => rule with { Level = null })];
        var after = change(before);

        // The package's passage, once per folder: an earlier site brought it, or its Read, which includes it
        after = [.. after.Where((rule, index) => rule.OwnerName != Environment.UserName || after.FindLastIndex(other => other.OwnerType == rule.OwnerType && other.OwnerName == rule.OwnerName) == index)];

        if (after.Select(rule => rule with { OwnerId = null }).ToHashSet().SetEquals(before.Select(rule => rule with { OwnerId = null })))
        {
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
            Rules = after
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
    /// Null, logged, for an entry DSM describes only in part although every listing requests AdditionalPathSizeTimeFields:
    /// one odd entry must not fail the whole listing.
    /// </summary>
    private FsEntry? CreateFsEntry(FileStationFile file)
    {
        if (file.Additional is { RealPath: { } realPath, Time.ModifyTime: { } modified })
        {
            return new(file.Path, file.Name, file.IsDirectory, realPath, Size: file.IsDirectory ? null : file.Additional.Size, Modified: DateTimeOffset.FromUnixTimeSeconds(modified).LocalDateTime);
        }

        LogIncompleteEntrySkipped(file.Path);
        return null;
    }

    /// <summary>
    /// Null, logged, for a share DSM describes only in part, as for a file.
    /// </summary>
    private FsEntry? CreateFsEntry(FileStationShare share)
    {
        if (share.Additional is { RealPath: { } realPath, Time.ModifyTime: { } modified })
        {
            return new(share.Path, share.Name, share.IsDirectory, realPath, Size: null, Modified: DateTimeOffset.FromUnixTimeSeconds(modified).LocalDateTime);
        }

        LogIncompleteEntrySkipped(share.Path);
        return null;
    }

    /// <summary>
    /// Validates a DSM virtual path to prevent path traversal attacks. It reaches this service through the circuit, never
    /// URL-decoded, and DSM gets it form-encoded once: a percent sequence in it is part of a name.
    /// </summary>
    private static bool IsPathValid(string path) => !String.IsNullOrWhiteSpace(path) && !path.Contains(PathTraversalLiteral);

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
    /// Logs a site's account given its application's folder.
    /// </summary>
    [LoggerMessage(EventId = 1100013, Level = LogLevel.Information, Message = "{Account} given the folder of {ApplicationPath}, and refused the rest of its shared folder")]
    private partial void LogSiteAccessGranted(string account, string applicationPath);

    /// <summary>
    /// Logs a folder whose entries for a site could not be read, so not taken back: deleted, usually.
    /// </summary>
    [LoggerMessage(EventId = 1100022, Level = LogLevel.Warning, Message = "A site's access to {SharePath} not taken back: DSM gave no permissions for it (error code {ErrorCode})")]
    private partial void LogSiteAccessNotRevoked(string sharePath, int? errorCode);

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
    [LoggerMessage(EventId = 1100018, Level = LogLevel.Error, Message = "Giving a site access to {ApplicationPath} failed")]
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

    /// <summary>
    /// Logs a listed entry left out because DSM's answer lacks its real path or its modification time.
    /// </summary>
    [LoggerMessage(EventId = 1100021, Level = LogLevel.Warning, Message = "{Path} left out of the listing: DSM's answer lacks its real path or modification time")]
    private partial void LogIncompleteEntrySkipped(string path);

    #endregion
}
