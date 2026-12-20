using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Microsoft.Deployment.DotNet.Releases;

namespace Askyl.Dsm.WebHosting.Tools.Runtime;

/// <summary>
/// Lists and downloads ASP.NET Core runtime releases.
/// </summary>
public sealed partial class DownloaderService(ILogger<DownloaderService> logger, IConfiguration configuration, TimeProvider timeProvider, IHttpClientFactory httpClientFactory) : IDownloaderService
{
    #region Constants

    private const string ArchitectureX64 = "x64";

    private const string ArchitectureArm = "arm";

    private const string ArchitectureArm64 = "arm64";

    private const string OsLinux = "linux";

    private const string OsOsx = "osx";

    private const string OsWindows = "windows";

    private const string UnableToRetrieveProductsErrorMessage = "Unable to retrieve products";

    private const string NoProductsReturnedErrorMessage = "No products returned by ProductCollection";

    private const string UnableToRetrieveReleasesErrorMessage = "Unable to retrieve releases";

    private const string ReleaseLookupTimedOutErrorMessage = "Microsoft's release index did not answer in time";

    private const string AspNetCoreRuntimeVersionNotFoundErrorMessage = "ASP.NET Core runtime version {0} not found.";

    private const string ProductVersionNotFoundErrorMessage = "Product Version {0} not found.";

    private const string ConfiguredProductVersionNotFoundErrorMessage = "Configured product Version {0} not found.";

    private const string NoReleaseFileForRuntimeIdentifierErrorMessage = "No release file found for runtime identifier {0}.";

    private const string HashMismatchErrorMessage = "{0} does not match the SHA-512 Microsoft's release index gives for it";

    private const string DownloadStalledErrorMessage = "The download of {0} received nothing for {1} seconds";

    /// <summary>
    /// A .NET release lookup's whole budget, Microsoft's index and a channel's releases together: it must end within
    /// the page's own wait, so the user hears why rather than watching a spinner.
    /// </summary>
    private const int ReleaseLookupTimeoutSeconds = 20;

    /// <summary>
    /// How long a runtime download may go without receiving a byte. Only a stall ends it: a slow link keeps it going for
    /// as long as the archive, tens of MB, takes, where a deadline on the whole would make the install impossible.
    /// </summary>
    internal const int DownloadIdleTimeoutSeconds = 60;

    private const int DownloadBufferSize = 81920;

    #endregion

    /// <summary>
    /// The releases index, null for the library's default; a test points it at a server that never answers.
    /// </summary>
    internal Uri? ReleasesIndex { get; init; }

    /// <summary>
    /// Downloads a specific version of ASP.NET Core runtime into <paramref name="destinationDirectory"/>.
    /// </summary>
    public async Task<string> DownloadVersionToAsync(string version, string? channelVersion, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        var release = await LookupAsync(async token =>
        {
            var product = await GetProductAsync(channelVersion, false, token).ConfigureAwait(false);
            return await GetReleaseByVersionAsync(product, version, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        var fileName = await DownloadReleaseToAsync(release, destinationDirectory, cancellationToken).ConfigureAwait(false);

        return fileName;
    }

    /// <summary>
    /// Returns ASP.NET Core runtime releases for a channel (explicit, configured, or latest fallback).
    /// </summary>
    public async Task<IReadOnlyList<AspNetCoreReleaseInfo>> GetAspNetCoreReleasesAsync(string? channelVersion = null, CancellationToken cancellationToken = default)
        => await LookupAsync(token => GetAspNetCoreReleasesWithinDeadlineAsync(channelVersion, token), cancellationToken).ConfigureAwait(false);

    private async Task<IReadOnlyList<AspNetCoreReleaseInfo>> GetAspNetCoreReleasesWithinDeadlineAsync(string? channelVersion, CancellationToken cancellationToken)
    {
        var product = await GetProductAsync(channelVersion, false, cancellationToken).ConfigureAwait(false);
        var releases = await product.GetReleasesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        var isProductLts = product.ReleaseType == ReleaseType.LTS;

        return [.. releases.Where(r => r.AspNetCoreRuntime is not null)
                           .Select(r =>
                                    {
                                        var version = r.AspNetCoreRuntime!.Version.ToString();

                                        return new AspNetCoreReleaseInfo(version, product.ProductVersion, r.ReleaseDate, r.IsSecurityUpdate, isProductLts, ConvertReleaseType(product.ReleaseType));
                                    })
                           .OrderByDescending(x => x.ReleaseDate)
                           .ThenByDescending(x => x.Version, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Returns available ASP.NET Core channels (products) ordered by descending semantic Version.
    /// </summary>
    public async Task<IReadOnlyList<AspNetCoreReleaseInfo>> GetAspNetCoreChannelsAsync(CancellationToken cancellationToken = default)
    {
        var products = await LookupAsync(GetProductsAsync, cancellationToken).ConfigureAwait(false);

        return [.. products.Select(p => (Product: p, Parsed: Version.TryParse(p.ProductVersion, out var v) ? v : new Version(0, 0)))
                           .OrderByDescending(t => t.Parsed)
                           .Select(t => AspNetCoreReleaseInfo.CreateChannel(t.Product.ProductVersion, t.Product.ReleaseType == ReleaseType.LTS, ConvertReleaseType(t.Product.ReleaseType)))];
    }

    /// <summary>
    /// Runs a release lookup within <see cref="ReleaseLookupTimeoutSeconds"/>. The library takes no
    /// token: past the deadline, or once the caller cancels, the wait ends here and the abandoned request runs out on the
    /// library's own HttpClient. A deadline reads as the index being unreachable, which callers already name.
    /// </summary>
    private async Task<T> LookupAsync<T>(Func<CancellationToken, Task<T>> lookup, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(ReleaseLookupTimeoutSeconds), timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        try
        {
            return await lookup(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException(ReleaseLookupTimedOutErrorMessage, new TimeoutException());
        }
    }

    private async Task<ProductCollection> GetProductsAsync(CancellationToken cancellationToken)
    {
        var products = await (ReleasesIndex is null ? ProductCollection.GetAsync() : ProductCollection.GetAsync(ReleasesIndex)).WaitAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(UnableToRetrieveProductsErrorMessage);

        if (products.Count == 0)
        {
            throw new InvalidOperationException(NoProductsReturnedErrorMessage);
        }

        return products;
    }

    private async Task<Product> GetProductAsync(string? desiredChannelVersion, bool strictWhenConfigured, CancellationToken cancellationToken)
    {
        var products = await GetProductsAsync(cancellationToken).ConfigureAwait(false);

        if (!String.IsNullOrWhiteSpace(desiredChannelVersion))
        {
            if (TryGetProductByVersion(products, desiredChannelVersion, strictWhenConfigured, String.Format(ProductVersionNotFoundErrorMessage, desiredChannelVersion), out var result))
            {
                return result!;
            }
        }

        var configured = configuration[ApplicationConstants.ChannelVersionKey];

        if (!String.IsNullOrWhiteSpace(configured) && !String.Equals(configured, desiredChannelVersion, StringComparison.OrdinalIgnoreCase))
        {
            if (TryGetProductByVersion(products, configured, strictWhenConfigured, String.Format(ConfiguredProductVersionNotFoundErrorMessage, configured), out var result))
            {
                return result!;
            }
        }

        return products.Select(p => (Product: p, Parsed: Version.TryParse(p.ProductVersion, out var v) ? v : new Version(0, 0)))
                       .OrderByDescending(t => t.Parsed)
                       .First().Product;
    }

    private async Task<ProductRelease> GetReleaseByVersionAsync(Product product, string version, CancellationToken cancellationToken)
    {
        var releases = await product.GetReleasesAsync().WaitAsync(cancellationToken).ConfigureAwait(false);

        if (releases is null || releases.Count == 0)
        {
            throw new InvalidOperationException(UnableToRetrieveReleasesErrorMessage);
        }

        var release = releases.FirstOrDefault(r => r.AspNetCoreRuntime is not null &&
                                                   String.Equals(r.AspNetCoreRuntime.Version.ToString(), version, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException(String.Format(AspNetCoreRuntimeVersionNotFoundErrorMessage, version));

        return release;
    }

    private async Task<string> DownloadReleaseToAsync(ProductRelease release, string destinationPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var rid = DetectRuntimeIdentifier();
        var file = release.AspNetCoreRuntime.Files.FirstOrDefault(f => String.Equals(f.Rid, rid, StringComparison.OrdinalIgnoreCase)) ?? throw new FileNotFoundException(String.Format(NoReleaseFileForRuntimeIdentifierErrorMessage, rid));

        return await DownloadFileToAsync(file.Address, file.FileName, file.Hash, destinationPath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Downloads a release file into <paramref name="directory"/> and returns its path, once its SHA-512 is the
    /// <paramref name="sha512"/> the release index gives; nothing is left behind otherwise.
    /// </summary>
    internal async Task<string> DownloadFileToAsync(
        Uri address, string fileName, string sha512, string directory, CancellationToken cancellationToken)
    {
        var fullDestinationPath = GetDownloadPath(directory, fileName);
        LogGettingFullPath(fullDestinationPath);

        LogDownloadStarted(fileName, fullDestinationPath);

        try
        {
            await RemoveOnFailureAsync(() => StreamToFileAsync(address, fullDestinationPath, sha512, cancellationToken), fullDestinationPath).ConfigureAwait(false);

            var size = new FileInfo(fullDestinationPath).Length;
            LogDownloadCompleted(fullDestinationPath, size);
        }
        catch (Exception ex)
        {
            LogDownloadFailed(ex, fileName);
            throw;
        }

        return fullDestinationPath;
    }

    /// <summary>
    /// Copies the response to <paramref name="path"/> as it arrives, hashing it on the way: the archive never sits whole in
    /// memory. Each read has <see cref="DownloadIdleTimeoutSeconds"/>, the whole download no limit.
    /// </summary>
    private async Task StreamToFileAsync(Uri address, string path, string sha512, CancellationToken cancellationToken)
    {
        var idleTimeout = TimeSpan.FromSeconds(DownloadIdleTimeoutSeconds);
        using var idle = new CancellationTokenSource(idleTimeout, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, idle.Token);

        try
        {
            // HttpClient's own 100-second Timeout ends with the headers here: it spans the body only when it buffers it
            using var response = await httpClientFactory.CreateClient().GetAsync(address, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var body = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            await using var archive = File.Create(path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
            var buffer = new byte[DownloadBufferSize];
            int read;

            while ((read = await body.ReadAsync(buffer, linked.Token).ConfigureAwait(false)) > 0)
            {
                idle.CancelAfter(idleTimeout);
                hash.AppendData(buffer, 0, read);
                await archive.WriteAsync(buffer.AsMemory(0, read), linked.Token).ConfigureAwait(false);
            }

            // The release library checked it before; a mirror or a proxy serving another file must not reach the extraction
            if (!String.Equals(Convert.ToHexString(hash.GetHashAndReset()), sha512, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(String.Format(HashMismatchErrorMessage, Path.GetFileName(path)));
            }
        }
        catch (OperationCanceledException) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(String.Format(DownloadStalledErrorMessage, Path.GetFileName(path), DownloadIdleTimeoutSeconds));
        }
    }

    /// <summary>
    /// Runs the download, and deletes what it left at <paramref name="path"/> if it fails: the archive is written in place,
    /// so a failed write (a full volume), a stall or a hash mismatch would leave part or all of it behind, which no
    /// install of another version replaces.
    /// </summary>
    internal static async Task RemoveOnFailureAsync(Func<Task> download, string path)
    {
        try
        {
            await download().ConfigureAwait(false);
        }
        catch
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The download's own failure is the one to report, and the caller logs it
            }

            throw;
        }
    }

    /// <summary>
    /// The archive's path in <paramref name="directory"/>: the release index names the file, so only its last segment is kept.
    /// </summary>
    internal static string GetDownloadPath(string directory, string fileName)
    {
        var name = Path.GetFileName(fileName);

        ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(fileName));

        return Path.Combine(directory, name);
    }

    /// <summary>
    /// The runtime identifier of the release file this machine runs, such as <c>linux-arm64</c>.
    /// </summary>
    private string DetectRuntimeIdentifier()
    {
        var architecture = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => ArchitectureX64,
            Architecture.Arm => ArchitectureArm,
            Architecture.Arm64 => ArchitectureArm64,
            var other => throw new NotSupportedException($"Architecture {other} is not supported")
        };

        LogDetectedArchitecture(architecture);

        var os = DetectOS();

        LogDetectedOS(os);

        return $"{os}-{architecture}";
    }

    /// <summary>
    /// The package runs on Linux; a debug build also on macOS or Windows, for local runs.
    /// </summary>
    private static string DetectOS()
    {
        if (OperatingSystem.IsLinux())
        {
            return OsLinux;
        }

#if DEBUG
        if (OperatingSystem.IsMacOS())
        {
            return OsOsx;
        }

        if (OperatingSystem.IsWindows())
        {
            return OsWindows;
        }
#endif

        throw new NotSupportedException("Operating System is not supported");
    }

    private static AspNetCoreReleaseType ConvertReleaseType(ReleaseType releaseType)
        => (AspNetCoreReleaseType)releaseType;

    /// <summary>
    /// Finds a product by version; when missing, throws <paramref name="errorMessage"/> in strict mode, else returns false.
    /// </summary>
    private static bool TryGetProductByVersion(IReadOnlyList<Product> products, string version, bool strictMode, string errorMessage, out Product? result)
    {
        var product = products.FirstOrDefault(p => String.Equals(p.ProductVersion, version, StringComparison.OrdinalIgnoreCase));

        if (product is not null)
        {
            result = product;
            return true;
        }

        if (strictMode)
        {
            throw new InvalidOperationException(errorMessage);
        }

        result = null;
        return false;
    }

    #region Logging

    /// <summary>
    /// Logs full file path resolution.
    /// </summary>
    [LoggerMessage(EventId = 1200006, Level = LogLevel.Debug, Message = "Getting full file path: {FullPath}")]
    private partial void LogGettingFullPath(string fullPath);

    /// <summary>
    /// Logs download start with file name and destination.
    /// </summary>
    [LoggerMessage(EventId = 2400001, Level = LogLevel.Information, Message = "Downloading {FileName} to {Destination}")]
    private partial void LogDownloadStarted(string fileName, string destination);

    /// <summary>
    /// Logs download completion with size.
    /// </summary>
    [LoggerMessage(EventId = 2400002, Level = LogLevel.Information, Message = "Download completed: {Destination} ({Size} bytes)")]
    private partial void LogDownloadCompleted(string destination, long size);

    /// <summary>
    /// Logs download failure.
    /// </summary>
    [LoggerMessage(EventId = 2400004, Level = LogLevel.Error, Message = "Download failed: {FileName}")]
    private partial void LogDownloadFailed(Exception ex, string fileName);

    /// <summary>
    /// Logs detected CPU architecture.
    /// </summary>
    [LoggerMessage(EventId = 2300001, Level = LogLevel.Information, Message = "Detected architecture = {Architecture}")]
    private partial void LogDetectedArchitecture(string architecture);

    /// <summary>
    /// Logs detected operating system.
    /// </summary>
    [LoggerMessage(EventId = 2300002, Level = LogLevel.Information, Message = "Detected OS = {OperatingSystem}")]
    private partial void LogDetectedOS(string operatingSystem);

    #endregion
}
