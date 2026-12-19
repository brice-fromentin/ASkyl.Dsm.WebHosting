using System.Net;
using System.Net.Sockets;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Tools.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Runtime;

/// <summary>
/// Release lookups against an index that accepts the connection and never answers: the hang a refused connection never
/// shows, and the one that held the framework dialog open.
/// </summary>
public sealed class DownloaderServiceTests : IDisposable
{
    readonly TcpListener _silentIndex = new(IPAddress.Loopback, 0);

    public DownloaderServiceTests() => _silentIndex.Start();

    public void Dispose() => _silentIndex.Stop();

    DownloaderService CreateService(TimeProvider timeProvider)
        => new(NullLogger<DownloaderService>.Instance, new ConfigurationBuilder().AddInMemoryCollection([new(ApplicationConstants.ChannelVersionKey, "10.0")]).Build(), timeProvider)
        {
            ReleasesIndex = new Uri($"http://{IPAddress.Loopback}:{((IPEndPoint)_silentIndex.LocalEndpoint).Port}/releases-index.json")
        };

    [Fact]
    public async Task GetAspNetCoreChannelsAsync_AnIndexThatNeverAnswers_FailsAsUnreachableAtItsDeadline()
    {
        var lookup = CreateService(new ExpiredTimeProvider()).GetAspNetCoreChannelsAsync();

        // Bounded from outside too: without its own deadline the lookup would hang the run instead of failing
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => lookup.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.IsType<TimeoutException>(error.InnerException);
    }

    [Fact]
    public async Task GetAspNetCoreReleasesAsync_TheDialogClosed_StopsWaitingAtOnce()
    {
        using var closed = new CancellationTokenSource();
        var lookup = CreateService(TimeProvider.System).GetAspNetCoreReleasesAsync("10.0", closed.Token);

        await closed.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task RemoveOnFailureAsync_ADownloadFailingWhileWriting_LeavesNoPartialArchive()
    {
        // As the release library on a full volume: part of the archive written in place, then the write fails
        var folder = Directory.CreateTempSubdirectory("adwh-download-").FullName;

        try
        {
            var archive = Path.Combine(folder, "aspnetcore-runtime.tar.gz");

            await Assert.ThrowsAsync<IOException>(() => DownloaderService.RemoveOnFailureAsync(async () =>
            {
                await File.WriteAllBytesAsync(archive, new byte[4096]);
                throw new IOException("No space left on device");
            }, archive));

            Assert.False(File.Exists(archive));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void GetDownloadPath_KeepsOnlyTheFileNameTheIndexGives()
    {
        // The release index names the file: a path in that name must not move the download out of its folder
        Assert.Equal(Path.Combine("downloads", "passwd"), DownloaderService.GetDownloadPath("downloads", "../etc/passwd"));
        Assert.Equal(Path.Combine("downloads", "aspnetcore.tar.gz"), DownloaderService.GetDownloadPath("downloads", "aspnetcore.tar.gz"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("///")]
    public void GetDownloadPath_NoFileName_Throws(string fileName)
    {
        Assert.ThrowsAny<ArgumentException>(() => DownloaderService.GetDownloadPath("downloads", fileName));
    }
}
