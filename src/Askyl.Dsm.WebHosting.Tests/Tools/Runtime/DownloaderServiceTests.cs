using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Askyl.Dsm.WebHosting.Tests.Ui;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Tools.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Runtime;

/// <summary>
/// Release lookups against an index that accepts the connection and never answers: the hang a refused connection never
/// shows, and the one that held the framework dialog open; and against a trimmed copy of Microsoft's index, served on
/// loopback. Downloads against a fake server whose body the test hands out. Nothing here reaches the network.
/// </summary>
public sealed class DownloaderServiceTests : IDisposable
{
    #region Constants

    const string ArchiveName = "aspnetcore-runtime.tar.gz";

    static readonly Uri ArchiveAddress = new($"https://example.invalid/{ArchiveName}");

    /// <summary>
    /// Where the index's channel links name the server serving them, whose port is known only once it listens.
    /// </summary>
    const string ServerPlaceholder = "{server}";

    const string LtsChannel = "10.0";

    const string LatestLtsRelease = "10.0.1";

    /// <summary>
    /// The newest channel's latest release: the index's preview channel.
    /// </summary>
    const string NewestRelease = "11.0.0-preview.1.26104.118";

    /// <summary>
    /// Where the fixture's files are, as Microsoft names them; the fake download serves each file's name as its content.
    /// </summary>
    const string ReleaseFilesAddress = "https://builds.example.invalid/dotnet/aspnetcore/Runtime";

    static readonly string ReleasesFixture = Path.Combine(UiSourceAuditTests.SourceRoot(), "Askyl.Dsm.WebHosting.Tests", "Tools", "Runtime", "Releases");

    #endregion

    readonly TcpListener _silentIndex = new(IPAddress.Loopback, 0);
    readonly string _folder = Directory.CreateTempSubdirectory("adwh-download-").FullName;

    public DownloaderServiceTests() => _silentIndex.Start();

    public void Dispose()
    {
        _silentIndex.Stop();
        Directory.Delete(_folder, recursive: true);
    }

    DownloaderService CreateService(TimeProvider timeProvider)
        => new(NullLogger<DownloaderService>.Instance, new ConfigurationBuilder().AddInMemoryCollection([new(ApplicationConstants.ChannelVersionKey, "10.0")]).Build(), timeProvider, Mock.Of<IHttpClientFactory>())
        {
            ReleasesIndex = new Uri($"http://{IPAddress.Loopback}:{((IPEndPoint)_silentIndex.LocalEndpoint).Port}/releases-index.json")
        };

    /// <summary>
    /// A downloader whose every request is answered with <paramref name="body"/>.
    /// </summary>
    internal static DownloaderService Serving(HttpContent body, TimeProvider timeProvider)
    {
        var client = new HttpClient(new Answering(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = body }));

        return new(NullLogger<DownloaderService>.Instance, new ConfigurationBuilder().Build(), timeProvider, Mock.Of<IHttpClientFactory>(factory => factory.CreateClient(It.IsAny<string>()) == client));
    }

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
        // As on a full volume: part of the archive written in place, then the write fails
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

    [Fact]
    public async Task DownloadFileToAsync_WritesTheBodyAsItArrives_NotOnceWhole()
    {
        // Buffered, the whole archive, tens of MB, sat in the interface's memory before its first byte reached the disk
        var first = RandomNumberGenerator.GetBytes(64 * 1024);
        var second = RandomNumberGenerator.GetBytes(64 * 1024);
        var body = new DripStream();
        var download = Serving(new StreamContent(body), TimeProvider.System)
            .DownloadFileToAsync(ArchiveAddress, ArchiveName, Convert.ToHexStringLower(SHA512.HashData([.. first, .. second])), _folder, CancellationToken.None);

        body.Send(first);

        // The second read starts once the first chunk is handled, while the rest of the body has not arrived
        Assert.True(await body.ReadingAsync());
        Assert.True(await body.ReadingAsync());
        Assert.Equal(first.Length, new FileInfo(Path.Combine(_folder, ArchiveName)).Length);
        body.Send(second);
        body.End();

        var path = await download;
        Assert.Equal([.. first, .. second], File.ReadAllBytes(path));
    }

    [Fact]
    public async Task DownloadFileToAsync_ASlowLinkGoesOn_AStalledOneFailsAtItsIdleTimeout()
    {
        // 100 seconds for the whole download made an install impossible on a slow link: only a read that stalls ends it
        var time = new ManualTimeProvider();
        var body = new DripStream();
        var almostIdle = TimeSpan.FromSeconds(DownloaderService.DownloadIdleTimeoutSeconds - 1);
        var download = Serving(new StreamContent(body), time).DownloadFileToAsync(ArchiveAddress, ArchiveName, String.Empty, _folder, CancellationToken.None);

        // A chunk a little under the idle timeout apart, three times: longer in all than HttpClient's 100 seconds
        for (var chunk = 0; chunk < 3; chunk++)
        {
            Assert.True(await body.ReadingAsync());
            time.Advance(almostIdle);
            body.Send(new byte[1024]);
        }

        Assert.True(await body.ReadingAsync());
        time.Advance(TimeSpan.FromSeconds(DownloaderService.DownloadIdleTimeoutSeconds));

        await Assert.ThrowsAsync<TimeoutException>(() => download.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(File.Exists(Path.Combine(_folder, ArchiveName)));
    }

    /// <summary>
    /// A downloader looking releases up in the fixture <paramref name="releases"/> serves; its downloads, recorded in
    /// <paramref name="requested"/>, never leave the process.
    /// </summary>
    static DownloaderService LookingUpIn(WebApplication releases, string? configuredChannel = LtsChannel, List<Uri>? requested = null)
    {
        var client = new HttpClient(new Answering(request =>
        {
            requested?.Add(request.RequestUri!);
            return new(HttpStatusCode.OK) { Content = new StringContent(Path.GetFileName(request.RequestUri!.LocalPath)) };
        }));

        return new(NullLogger<DownloaderService>.Instance, new ConfigurationBuilder().AddInMemoryCollection([new(ApplicationConstants.ChannelVersionKey, configuredChannel)]).Build(), TimeProvider.System, Mock.Of<IHttpClientFactory>(factory => factory.CreateClient(It.IsAny<string>()) == client))
        {
            ReleasesIndex = new Uri($"{releases.Urls.First()}/releases-index.json")
        };
    }

    /// <summary>
    /// Serves the fixture on a loopback port, the index's channel links pointed at that port: the release library
    /// fetches with an HttpClient of its own, which no handler of the test's can stand in for.
    /// </summary>
    static async Task<WebApplication> ServeReleasesAsync()
    {
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();

        app.Run(async context =>
        {
            var path = Path.Combine(ReleasesFixture, context.Request.Path.Value!.TrimStart('/'));

            if (!File.Exists(path))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await context.Response.WriteAsync((await File.ReadAllTextAsync(path)).Replace(ServerPlaceholder, $"{context.Request.Scheme}://{context.Request.Host}", StringComparison.Ordinal));
        });
        await app.StartAsync();

        return app;
    }

    [Fact]
    public async Task GetAspNetCoreChannelsAsync_ListsTheIndexsChannels_NewestFirst()
    {
        await using var releases = await ServeReleasesAsync();

        var channels = await LookingUpIn(releases).GetAspNetCoreChannelsAsync();

        // By version: as text, 9.0 would come first
        Assert.Equal(["11.0 STS", "10.0 LTS", "9.0 STS"], channels.Select(channel => $"{channel.ProductVersion} {channel.ReleaseType}"));
        Assert.Equal([false, true, false], channels.Select(channel => channel.IsLts));
        Assert.All(channels, channel => Assert.Empty(channel.Version));
    }

    [Fact]
    public async Task GetAspNetCoreReleasesAsync_ListsTheChannelsReleases_NewestFirst_ACandidateIncluded()
    {
        await using var releases = await ServeReleasesAsync();

        var channel = await LookingUpIn(releases).GetAspNetCoreReleasesAsync(LtsChannel);

        Assert.Equal([LatestLtsRelease, "10.0.0", "10.0.0-rc.2.25502.107"], channel.Select(release => release.Version));
        Assert.Equal([true, false, false], channel.Select(release => release.IsSecurity));
        Assert.All(channel, release => Assert.Equal((LtsChannel, true), (release.ProductVersion, release.IsLts)));
    }

    [Theory]
    [InlineData(null, null, NewestRelease)]
    [InlineData(null, "9.0", "9.0.11")]
    [InlineData(null, "8.0", NewestRelease)]
    [InlineData("9.0", LtsChannel, "9.0.11")]
    [InlineData("8.0", LtsChannel, NewestRelease)]
    public async Task GetAspNetCoreReleasesAsync_ReadsTheChannelChosen_TheConfiguredOneWhenNoneIs_ElseTheNewest(string? chosen, string? configured, string expectedLatest)
    {
        // The newest is the preview channel when the index lists one: nothing leaves previews out. A chosen channel the
        // index lacks gets the newest too, never the configured one (the maintainer's decision)
        await using var releases = await ServeReleasesAsync();

        var channel = await LookingUpIn(releases, configured).GetAspNetCoreReleasesAsync(chosen);

        Assert.Equal(expectedLatest, channel[0].Version);
    }

    [Fact]
    public async Task DownloadVersionToAsync_TakesThisMachinesFile_CheckedAgainstItsOwnHash()
    {
        // The service names no Windows file: a debug run there is unsupported
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        await using var releases = await ServeReleasesAsync();
        var requested = new List<Uri>();
        var fileName = $"aspnetcore-runtime-{LatestLtsRelease}-{RuntimeInformation.RuntimeIdentifier}.tar.gz";

        // The release lists musl and other architectures beside this one; another file's hash fails the download
        var path = await LookingUpIn(releases, requested: requested).DownloadVersionToAsync(LatestLtsRelease, LtsChannel, _folder);

        Assert.Equal([new Uri($"{ReleaseFilesAddress}/{LatestLtsRelease}/{fileName}")], requested);
        Assert.Equal(Path.Combine(_folder, fileName), path);
        Assert.Equal(fileName, File.ReadAllText(path));
    }

    [Fact]
    public async Task DownloadVersionToAsync_AVersionTheChannelLacks_FailsNamingIt_WithoutDownloading()
    {
        const string missing = "10.0.9";
        await using var releases = await ServeReleasesAsync();
        var requested = new List<Uri>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LookingUpIn(releases, requested: requested).DownloadVersionToAsync(missing, LtsChannel, _folder));

        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
        Assert.Empty(requested);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
    }

    sealed class Answering(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    /// <summary>
    /// A response body the test hands out chunk by chunk, each no larger than a read; every read says it has started.
    /// </summary>
    sealed class DripStream : Stream
    {
        readonly Channel<byte[]> _chunks = Channel.CreateUnbounded<byte[]>();
        readonly SemaphoreSlim _reads = new(0);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Send(byte[] chunk) => _chunks.Writer.TryWrite(chunk);

        public void End() => _chunks.Writer.Complete();

        /// <summary>
        /// Waits for the next read to start; false if none does within five seconds.
        /// </summary>
        public Task<bool> ReadingAsync() => _reads.WaitAsync(TimeSpan.FromSeconds(5));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _reads.Release();

            if (!await _chunks.Reader.WaitToReadAsync(cancellationToken))
            {
                return 0;
            }

            var chunk = await _chunks.Reader.ReadAsync(cancellationToken);
            chunk.CopyTo(buffer);
            return chunk.Length;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
