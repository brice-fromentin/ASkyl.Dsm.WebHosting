using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.Share;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.Share;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.User;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.Share;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.User;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;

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

    /// <summary>
    /// Tells the package's accounts and tasks in DSM's own lists.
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

    /// <summary>
    /// How long a keeper sent away gets to end with all it had started.
    /// </summary>
    private const int LeftoverSeconds = 5;

    private const int LeftoverPollMilliseconds = 100;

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
            var existing = keepers.FindAccountId(site.Account);
            var accountId = existing ?? await CreateAccountAsync(site, cancellationToken);
            var access = AccessOf(site);

            await keepers.CreateFolderAsync(site.Account, renew: existing is null, cancellationToken);
            await RefuseSharesAsync(site.Account, share => share != access.ShareName, cancellationToken);

            var granted = await fileSystem.GrantSiteAccessAsync(access, cancellationToken);

            if (!granted.Success)
            {
                return granted;
            }

            await SaveTaskAsync(site.Account, accountId, cancellationToken);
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
            // A shared folder created since is as open to DSM's users as its creator made it
            var shareName = AccessOf(site).ShareName;
            await RefuseSharesAsync(site.Account, share => share != shareName, cancellationToken);

            // DSM hands the task it runs the administrator's session, in an environment any process of the account can read
            var ended = await CheckEndedAsync(site, cancellationToken);

            if (ended.Success)
            {
                await CallAsync<ApiResponseBase<object>>(new EventTaskParameters<EventTaskName>(ApiConstants.MethodRun, new() { Name = site.Account }), cancellationToken);
            }

            return ended;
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

    public async Task<ApiResult> CheckEndedAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();

        while (keepers.IsAvailable && keepers.FindProcesses(site.Account) is { Count: > 0 } left)
        {
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(LeftoverSeconds))
            {
                LogProcessesLeft(site.Name, site.Account, String.Join(", ", left));
                return ApiResult.CreateFailure(localizer[LK.Error.SiteProcessesLeft, site.Name]);
            }

            await Task.Delay(LeftoverPollMilliseconds, cancellationToken);
        }

        return ApiResult.CreateSuccess();
    }

    public async Task<ApiResult> MoveAsync(WebSiteConfiguration previous, WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        if (keepers.IsAvailable)
        {
            await TryAsync(site.Account, () => fileSystem.RevokeSiteAccessAsync(AccessOf(previous), cancellationToken));
        }

        return await PrepareAsync(site, cancellationToken);
    }

    public async Task<bool> RemoveAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        // Without a name, what is deleted below would be every site's folder
        if (!keepers.IsAvailable || site.Account.Length == 0)
        {
            return true;
        }

        // The account goes last: its permissions would stay behind it, naming nobody
        var removed = await TryAsync(site.Account, async () =>
        {
            await DeleteTaskAsync(site.Account, cancellationToken);
            return true;
        });

        if (keepers.FindAccountId(site.Account) is not null)
        {
            removed &= await TryAsync(site.Account, () => fileSystem.RevokeSiteAccessAsync(AccessOf(site), cancellationToken));
            removed &= await TryAsync(site.Account, async () =>
            {
                await RefuseSharesAsync(site.Account, _ => false, cancellationToken);
                return true;
            });
            removed &= await TryAsync(site.Account, async () =>
            {
                await CallAsync<ApiResponseBase<object>>(new CoreUserDeleteParameters(new() { Names = [site.Account] }), cancellationToken);
                return true;
            });
        }

        removed &= await TryAsync(site.Account, async () =>
        {
            await keepers.DeleteFolderAsync(site.Account);
            return true;
        });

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

    private async Task<int> CreateAccountAsync(WebSiteConfiguration site, CancellationToken cancellationToken)
    {
        var response = await CallAsync<CoreUserCreateResponse>(
            new CoreUserCreateParameters(new()
            {
                Name = site.Account,
                Password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(PasswordBytes)) + PasswordKinds,
                Description = localizer[LK.WebsiteConfig.AccountDescription, site.Name]
            }),
            cancellationToken);

        LogAccountCreated(site.Name, site.Account);

        return response.Data?.Uid ?? throw new InvalidOperationException($"DSM gave no id for account {site.Account}");
    }

    /// <summary>
    /// Sets DSM's "No access" on the shared folders told by <paramref name="isRefused"/> and lifts it from the others:
    /// every DSM account is in the "users" group, to which shared folders are often open.
    /// </summary>
    private async Task RefuseSharesAsync(string account, Func<string, bool> isRefused, CancellationToken cancellationToken)
    {
        var listed = await CallAsync<SharePermissionListResponse>(new SharePermissionParameters(new() { Account = account }), cancellationToken);

        // A share with entries of its own for the account, as the site's has once granted, is not DSM's "No access"
        List<SharePermission> changes = [.. (listed.Data?.Shares ?? [])
            .Where(share => share.IsDenied != isRefused(share.Name) && !(share.IsCustom && !isRefused(share.Name)))
            .Select(share => new SharePermission { Name = share.Name, IsDenied = isRefused(share.Name) })];

        if (changes.Count != 0)
        {
            await CallAsync<ApiResponseBase<object>>(new SharePermissionParameters(new() { Account = account, Permissions = changes }), cancellationToken);
        }
    }

    /// <summary>
    /// DSM answers success for a task it does not have.
    /// </summary>
    private Task<ApiResponseBase<object>> DeleteTaskAsync(string account, CancellationToken cancellationToken)
        => CallAsync<ApiResponseBase<object>>(new EventTaskParameters<EventTaskName>(ApiConstants.MethodDelete, new() { Name = account }), cancellationToken);

    private async Task SaveTaskAsync(string account, int accountId, CancellationToken cancellationToken)
    {
        var task = new EventTask
        {
            Name = account,
            Owner = new() { [accountId.ToString(CultureInfo.InvariantCulture)] = account },
            Operation = keepers.GetTaskScript(account)
        };

        await DeleteTaskAsync(account, cancellationToken);
        await CallAsync<ApiResponseBase<object>>(new EventTaskParameters<EventTask>(ApiConstants.MethodCreate, task), cancellationToken);
    }

    private async Task<R> CallAsync<R>(IApiParameters parameters, CancellationToken cancellationToken) where R : class, IApiResponse
    {
        var response = await dsmSession.ExecuteAsync<R>(parameters, cancellationToken);

        return response is { Success: true }
            ? response
            : throw new InvalidOperationException($"DSM refused {parameters.Name} {parameters.Method}. API error code: {response?.Error?.Code}");
    }

    /// <summary>
    /// One step of a removal: a failure is logged, and the next ones still run.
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
    /// Logs that DSM did not run a site's task.
    /// </summary>
    [LoggerMessage(EventId = 7800005, Level = LogLevel.Error, Message = "DSM did not run the task of site {SiteName} ({Account})")]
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
    /// Logs a site whose code outlived it, having killed its keeper: nothing of the package's can end it.
    /// </summary>
    [LoggerMessage(EventId = 7800008, Level = LogLevel.Error, Message = "Site {SiteName} still runs processes as {Account}: {Processes}. End them over SSH, or restart the NAS")]
    private partial void LogProcessesLeft(string siteName, string account, string processes);

    #endregion
}
