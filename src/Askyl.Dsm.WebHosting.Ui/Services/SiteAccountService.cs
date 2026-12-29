using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Share;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Share;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.User;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.Share;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// ISiteAccountService over DSM's account, share permission and task APIs. The account is disabled from its creation,
/// with a password nobody keeps: it only runs the site.
/// </summary>
public partial class SiteAccountService(
    ILogger<SiteAccountService> logger,
    IDsmSession dsmSession,
    IFileSystemService fileSystem,
    ISiteKeepers keepers,
    ILocalizer localizer) : ISiteAccountService
{
    #region Constants

    private const string ShareNameSeparator = ", ";

    /// <summary>
    /// DSM's answer to a change that holds a shared folder it cannot set, an encrypted one that is locked for instance.
    /// </summary>
    private const int ShareCannotBeSet = 3302;

    /// <summary>
    /// Tells the package's accounts in DSM's own lists, and to the task that starts their keepers.
    /// </summary>
    internal const string AccountPrefix = "adwh-";

    /// <summary>
    /// Of the site's name, in its account's: enough to recognise it.
    /// </summary>
    private const int NamePartMaxLength = 20;

    /// <summary>
    /// Hexadecimal characters ending the account's name: two sites may have names that read the same once cut.
    /// </summary>
    private const int NameSuffixLength = 4;

    private const int PasswordBytes = 24;

    /// <summary>
    /// One of each kind of character DSM's password rules can ask for.
    /// </summary>
    private const string PasswordKinds = "aA1!";

    private static readonly EventTaskName SitesTask = new() { Name = ApplicationConstants.SitesTaskName };

    #endregion

    public async Task<ApiResult> PrepareAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        if (!keepers.IsAvailable)
        {
            LogNoAccountsHere(site.Name);
            return ApiResult.CreateSuccess();
        }

        try
        {
            var access = AccessOf(site);

            if (!keepers.HasAccount(site.Account))
            {
                // What an account deleted in DSM leaves is open to that one alone. Before the new one is there, or a failure
                // between the two would have it pass for its own at the next try
                await TryAsync(site.Account, () => keepers.DeleteFolderAsync(site.Account));
                await CreateAccountAsync(site, cancellationToken);
            }

            await keepers.CreateFolderAsync(site.Account, cancellationToken);
            _ = await RefuseSharesAsync(site.Account, share => share != access.ShareName, cancellationToken);

            var granted = await fileSystem.GrantSiteAccessAsync(access, cancellationToken);

            if (!granted.Success)
            {
                return granted;
            }

            LogSitePrepared(site.Name, site.Account);

            return ApiResult.CreateSuccess();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogPreparationFailed(ex, site.Name, site.Account);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteAccountFailed]);
        }
    }

    public async Task<ApiResult> LaunchAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        if (!keepers.IsAvailable)
        {
            return ApiResult.CreateFailure(localizer[LK.Error.SiteAccountFailed]);
        }

        try
        {
            // DSM answers success as well for a task it does not have
            var found = await CallAsync<ApiResponseBase<EventTaskName>>(new EventTaskParameters(ApiConstants.MethodGet, SitesTask), cancellationToken);

            if (String.IsNullOrEmpty(found.Data?.Name))
            {
                LogSitesTaskMissing(site.Name, SitesTask.Name);
                return ApiResult.CreateFailure(localizer[LK.Error.SitesTaskMissing, SitesTask.Name]);
            }

            await CallAsync<ApiResponseBase<object>>(new EventTaskParameters(ApiConstants.MethodRun, SitesTask), cancellationToken);

            return ApiResult.CreateSuccess();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogLaunchFailed(ex, site.Name, site.Account);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteAccountFailed]);
        }
    }

    public async Task<ApiResult> MoveAsync(WebSiteConfiguration previous, WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        var closed = !keepers.IsAvailable || await TryAsync(site.Account, () => fileSystem.RevokeSiteAccessAsync(AccessOf(previous), cancellationToken));
        // Whatever came of it: undoing a move comes here too, and the site needs its folder back
        var prepared = await PrepareAsync(site, cancellationToken);

        // Left open, a folder another site may be given would still be this one's to write in
        return closed ? prepared : ApiResult.CreateFailure(localizer[LK.Error.SiteAccountFailed]);
    }

    public async Task<bool> RemoveAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        if (!keepers.IsAvailable || site.Account.Length == 0)
        {
            return true;
        }

        // First, or a start of another site would bring this one's keeper back. Nothing the administrator could delete in
        // DSM: a folder the site closed with chmod stays on disk
        await TryAsync(site.Account, () => keepers.DeleteFolderAsync(site.Account));
        // The site's code can freeze its keeper, and outlive every order of the package's: the task ends what has no folder
        await TryAsync(site.Account, () => CallAsync<ApiResponseBase<object>>(new EventTaskParameters(ApiConstants.MethodRun, SitesTask), cancellationToken));
        var removed = true;

        // The account goes last: its permissions would stay behind it, naming nobody
        if (keepers.HasAccount(site.Account))
        {
            removed &= await TryAsync(site.Account, () => fileSystem.RevokeSiteAccessAsync(AccessOf(site), cancellationToken));
            removed &= await TryAsync(site.Account, () => RefuseSharesAsync(site.Account, _ => false, cancellationToken));
            removed &= await TryAsync(site.Account, () => CallAsync<ApiResponseBase<object>>(new CoreUserDeleteParameters(new() { Names = [site.Account] }), cancellationToken));
        }

        if (removed)
        {
            LogAccountRemoved(site.Name, site.Account);
        }

        return removed;
    }

    #region Helpers

    /// <summary>
    /// The site's name as DSM's accounts take it, between the package's prefix and a few random characters.
    /// </summary>
    internal static string CreateAccountName(string siteName)
    {
        var name = new StringBuilder();

        // Decomposed, an accented letter leaves its base letter
        foreach (var character in siteName.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (Char.IsAsciiLetterOrDigit(character))
            {
                name.Append(character);
            }
            else if (name.Length > 0 && name[^1] != '-' && CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                name.Append('-');
            }
        }

        var part = name.ToString(0, Math.Min(name.Length, NamePartMaxLength)).Trim('-');

        return $"{AccountPrefix}{(part.Length == 0 ? String.Empty : $"{part}-")}{RandomNumberGenerator.GetHexString(NameSuffixLength, lowercase: true)}";
    }

    private static SiteAccessRequest AccessOf(WebSiteConfiguration site) => new(site.ApplicationPath, site.ApplicationRealPath, site.Account);

    private async Task CreateAccountAsync(WebSiteConfiguration site, CancellationToken cancellationToken)
    {
        await CallAsync<ApiResponseBase<object>>(
            new CoreUserCreateParameters(new()
            {
                Name = site.Account,
                Password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(PasswordBytes)) + PasswordKinds,
                Description = localizer[LK.WebsiteConfig.AccountDescription, site.Name]
            }),
            cancellationToken);

        LogAccountCreated(site.Name, site.Account);
    }

    /// <summary>
    /// Sets DSM's "No access" on the shared folders told by <paramref name="isRefused"/> and lifts it from the others:
    /// every DSM account is in the "users" group, to which shared folders are often open. False when a locked one keeps what
    /// it had.
    /// </summary>
    private async Task<bool> RefuseSharesAsync(string account, Func<string, bool> isRefused, CancellationToken cancellationToken)
    {
        var listed = await CallAsync<SharePermissionListResponse>(new SharePermissionParameters(new() { Account = account }), cancellationToken);

        // A share with entries of its own for the account, as the site's has once granted, is not DSM's "No access"
        List<SharePermission> changes = [.. (listed.Data?.Shares ?? [])
            .Where(share => share.IsDenied != isRefused(share.Name) && !(share.IsCustom && !isRefused(share.Name)))
            .Select(share => new SharePermission { Name = share.Name, IsDenied = isRefused(share.Name) })];

        if (changes.Count == 0)
        {
            return true;
        }

        var change = new SharePermissionParameters(new() { Account = account, Permissions = changes });
        var changed = await dsmSession.ExecuteAsync<ApiResponseBase<object>>(change, cancellationToken);

        if (changed is { Success: true })
        {
            return true;
        }

        if (changed?.Error?.Code != ShareCannotBeSet)
        {
            throw Refusal(change, changed);
        }

        // One locked shared folder in the change, and DSM refuses all of it: no site could start on that NAS. Left out after
        // that refusal only: one of a kind the package does not name would stay open to the site for nothing
        var settable = await CallAsync<SharePermissionListResponse>(new SharePermissionParameters(new() { Account = account, ShareTypes = SharePermissionQuery.Settable }), cancellationToken);
        var kept = changes.Select(change => change.Name).Except((settable.Data?.Shares ?? []).Select(share => share.Name)).ToHashSet();
        _ = changes.RemoveAll(change => kept.Contains(change.Name));

        if (changes.Count != 0)
        {
            await CallAsync<ApiResponseBase<object>>(new SharePermissionParameters(new() { Account = account, Permissions = changes }), cancellationToken);
        }

        if (kept.Count == 0)
        {
            return true;
        }

        LogSharesLocked(account, String.Join(ShareNameSeparator, kept));
        return false;
    }

    private async Task<R> CallAsync<R>(IApiParameters parameters, CancellationToken cancellationToken) where R : class, IApiResponse
    {
        var response = await dsmSession.ExecuteAsync<R>(parameters, cancellationToken);

        return response is { Success: true }
            ? response
            : throw Refusal(parameters, response);
    }

    private static InvalidOperationException Refusal(IApiParameters parameters, IApiResponse? response)
        => new($"DSM refused {parameters.Name} {parameters.Method}. API error code: {response?.Error?.Code}");

    private Task<bool> TryAsync(string account, Func<Task> step) => TryAsync(account, async () =>
    {
        await step();
        return true;
    });

    /// <summary>
    /// One step the rest does not depend on: a failure is logged, and the next ones still run.
    /// </summary>
    private async Task<bool> TryAsync(string account, Func<Task<bool>> step)
    {
        try
        {
            return await step();
        }
        catch (Exception ex)
        {
            LogRemovalStepFailed(ex, account);
            return false;
        }
    }

    #endregion

    #region Logging

    /// <summary>
    /// Logs a site saved without an account, outside DSM: a local run.
    /// </summary>
    [LoggerMessage(EventId = 7800001, Level = LogLevel.Warning, Message = "Site {SiteName} gets no account: this is not a NAS")]
    private partial void LogNoAccountsHere(string siteName);

    /// <summary>
    /// Logs the creation of a site's DSM account.
    /// </summary>
    [LoggerMessage(EventId = 7800002, Level = LogLevel.Information, Message = "DSM account {Account} created for site {SiteName}")]
    private partial void LogAccountCreated(string siteName, string account);

    /// <summary>
    /// Logs that a site has all it needs to run under its account.
    /// </summary>
    [LoggerMessage(EventId = 7800003, Level = LogLevel.Information, Message = "Site {SiteName} is ready to run as {Account}")]
    private partial void LogSitePrepared(string siteName, string account);

    /// <summary>
    /// Logs that a site's account, or what it needs, could not be set up.
    /// </summary>
    [LoggerMessage(EventId = 7800004, Level = LogLevel.Error, Message = "Preparing account {Account} for site {SiteName} failed")]
    private partial void LogPreparationFailed(Exception ex, string siteName, string account);

    /// <summary>
    /// Logs that DSM did not run the task for a site.
    /// </summary>
    [LoggerMessage(EventId = 7800005, Level = LogLevel.Error, Message = "DSM did not run its task for site {SiteName} ({Account})")]
    private partial void LogLaunchFailed(Exception ex, string siteName, string account);

    /// <summary>
    /// Logs the removal of a site's account and of everything made for it.
    /// </summary>
    [LoggerMessage(EventId = 7800006, Level = LogLevel.Information, Message = "DSM account {Account} of site {SiteName} removed")]
    private partial void LogAccountRemoved(string siteName, string account);

    /// <summary>
    /// Logs one step of a site's removal DSM refused; the others still run.
    /// </summary>
    [LoggerMessage(EventId = 7800007, Level = LogLevel.Error, Message = "Part of what {Account} had stays in DSM")]
    private partial void LogRemovalStepFailed(Exception ex, string account);

    /// <summary>
    /// Logs that DSM lacks the task the package's installation has it create.
    /// </summary>
    [LoggerMessage(EventId = 7800008, Level = LogLevel.Error, Message = "Site {SiteName} cannot start: DSM has no task '{Task}'. Installing the package again over this one, from Package Center, creates it")]
    private partial void LogSitesTaskMissing(string siteName, string task);

    /// <summary>
    /// Logs the shared folders left as they were for an account: closed or open to it, once unlocked or back.
    /// </summary>
    [LoggerMessage(EventId = 7800009, Level = LogLevel.Warning, Message = "DSM cannot set what {Account} may do in shared folders that are locked or out of reach: {Shares}")]
    private partial void LogSharesLocked(string account, string shares);

    #endregion
}
