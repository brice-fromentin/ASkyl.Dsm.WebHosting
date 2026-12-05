using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Microsoft.Deployment.DotNet.Releases;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tools.Runtime;

/// <summary>
/// Lists and downloads ASP.NET Core runtime releases.
/// </summary>
public sealed class DownloaderService(ILogger<ILogDownloaderService> logger, PlatformInfoService platformInfo, IFileManagerService fileManager) : IDownloaderService
{
    /// <summary>
    /// Downloads a specific version of ASP.NET Core runtime.
    /// </summary>
    public async Task<string> DownloadVersionToAsync(string version, string? channelVersion = null, bool skipDownloadIfExists = false, CancellationToken cancellationToken = default)
    {
        var product = await GetProductAsync(channelVersion, false, cancellationToken).ConfigureAwait(false);
        var release = await GetReleaseByVersionAsync(product, version, cancellationToken).ConfigureAwait(false);
        var fileName = await DownloadReleaseToAsync(release, InfrastructureConstants.Downloads, skipDownloadIfExists, cancellationToken).ConfigureAwait(false);

        return fileName;
    }

    /// <summary>
    /// Returns ASP.NET Core runtime releases for a channel (explicit, configured, or latest fallback).
    /// </summary>
    public async Task<IReadOnlyList<AspNetCoreReleaseInfo>> GetAspNetCoreReleasesAsync(string? channelVersion = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var product = await GetProductAsync(channelVersion, false, cancellationToken).ConfigureAwait(false);
        var releases = await product.GetReleasesAsync().ConfigureAwait(false);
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
        cancellationToken.ThrowIfCancellationRequested();

        var products = await ProductCollection.GetAsync().ConfigureAwait(false) ?? throw new InvalidOperationException(RuntimeConstants.UnableToRetrieveProductsErrorMessage);

        if (products.Count == 0)
        {
            throw new InvalidOperationException(RuntimeConstants.NoProductsReturnedErrorMessage);
        }

        return [.. products.Select(p => (Product: p, Parsed: Version.TryParse(p.ProductVersion, out var v) ? v : new Version(0, 0)))
                           .OrderByDescending(t => t.Parsed)
                           .Select(t => AspNetCoreReleaseInfo.CreateChannel(t.Product.ProductVersion, t.Product.ReleaseType == ReleaseType.LTS, ConvertReleaseType(t.Product.ReleaseType)))];
    }

    private async Task<Product> GetProductAsync(string? desiredChannelVersion, bool strictWhenConfigured, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var products = await ProductCollection.GetAsync().ConfigureAwait(false) ?? throw new InvalidOperationException(RuntimeConstants.UnableToRetrieveProductsErrorMessage);

        if (products.Count == 0)
        {
            throw new InvalidOperationException(RuntimeConstants.NoProductsReturnedErrorMessage);
        }

        if (!String.IsNullOrWhiteSpace(desiredChannelVersion))
        {
            if (TryGetProductByVersion(products, desiredChannelVersion, strictWhenConfigured, String.Format(RuntimeConstants.ProductVersionNotFoundErrorMessage, desiredChannelVersion), out var result))
            {
                return result!;
            }
        }

        var configured = platformInfo.ChannelVersion;

        if (!String.IsNullOrWhiteSpace(configured) && !String.Equals(configured, desiredChannelVersion, StringComparison.OrdinalIgnoreCase))
        {
            if (TryGetProductByVersion(products, configured, strictWhenConfigured, String.Format(RuntimeConstants.ConfiguredProductVersionNotFoundErrorMessage, configured), out var result))
            {
                return result!;
            }
        }

        return products.Select(p => (Product: p, Parsed: Version.TryParse(p.ProductVersion, out var v) ? v : new Version(0, 0)))
                       .OrderByDescending(t => t.Parsed)
                       .First().Product;
    }

    private async Task<ProductRelease> GetLatestReleaseAsync(Product product, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var releases = await product.GetReleasesAsync().ConfigureAwait(false) ?? throw new InvalidOperationException(RuntimeConstants.UnableToRetrieveReleasesErrorMessage);

        if (releases.Count == 0)
        {
            throw new InvalidOperationException(RuntimeConstants.NoReleasesForProductErrorMessage);
        }

        var latest = releases.FirstOrDefault(r => r.Version == product.LatestReleaseVersion) ?? releases.OrderByDescending(r => r.ReleaseDate).First();

        return latest;
    }

    private async Task<ProductRelease> GetReleaseByVersionAsync(Product product, string version, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var releases = await product.GetReleasesAsync().ConfigureAwait(false);

        if (releases is null || releases.Count == 0)
        {
            throw new InvalidOperationException(RuntimeConstants.UnableToRetrieveReleasesErrorMessage);
        }

        var release = releases.FirstOrDefault(r => r.AspNetCoreRuntime is not null &&
                                                   String.Equals(r.AspNetCoreRuntime.Version.ToString(), version, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException(String.Format(RuntimeConstants.AspNetCoreRuntimeVersionNotFoundErrorMessage, version));

        return release;
    }

    private async Task<string> DownloadReleaseToAsync(ProductRelease release, string destinationPath, bool skipDownloadIfExists, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var rid = $"{platformInfo.CurrentOS}-{platformInfo.CurrentArchitecture}";
        var file = release.AspNetCoreRuntime.Files.FirstOrDefault(f => String.Equals(f.Rid, rid, StringComparison.OrdinalIgnoreCase)) ?? throw new FileNotFoundException(String.Format(RuntimeConstants.NoReleaseFileForRuntimeIdentifierErrorMessage, rid));

        var fullDestinationPath = fileManager.GetFullName(destinationPath, file.FileName);

        if (skipDownloadIfExists && File.Exists(fullDestinationPath))
        {
            logger.DownloadSkipped(fullDestinationPath);
            return fullDestinationPath;
        }

        logger.DownloadStarted(file.FileName, fullDestinationPath);

        try
        {
            await file.DownloadAsync(fullDestinationPath).ConfigureAwait(false);

            var size = new FileInfo(fullDestinationPath).Length;
            logger.DownloadCompleted(fullDestinationPath, size);
        }
        catch (Exception ex)
        {
            logger.DownloadFailed(ex, file.FileName);
            throw;
        }

        return fullDestinationPath;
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
}
