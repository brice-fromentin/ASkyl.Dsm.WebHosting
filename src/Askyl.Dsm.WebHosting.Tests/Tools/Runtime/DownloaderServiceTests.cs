using System.Net;
using System.Net.Sockets;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Runtime;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Runtime;

/// <summary>
/// Release lookups against an index that accepts the connection and never answers: the hang a refused connection never
/// shows, and the one that held the framework dialog open.
/// </summary>
[Collection(AppSettingsFileCollection.Name)]
public sealed class DownloaderServiceTests : IDisposable
{
    readonly TcpListener _silentIndex = new(IPAddress.Loopback, 0);

    readonly string _settingsFilePath = Path.Combine(AppContext.BaseDirectory, ApplicationConstants.SettingsFileName);

    public DownloaderServiceTests()
    {
        // PlatformInfoService reads its channel there, and nothing else in the run writes it for this class
        File.WriteAllText(_settingsFilePath, @"{ ""Download"": { ""ChannelVersion"": ""10.0"" } }");
        _silentIndex.Start();
    }

    public void Dispose()
    {
        _silentIndex.Stop();
        File.Delete(_settingsFilePath);
    }

    DownloaderService CreateService(TimeProvider timeProvider)
        => new(Mock.Of<ILogger<ILogDownloaderService>>(), new PlatformInfoService(Mock.Of<ILogger<ILogPlatformInfoService>>()), Mock.Of<IFileManagerService>(), timeProvider)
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
    public void TheLookupDeadline_EndsBeforeTheBrowserStopsWaiting()
        => Assert.True(ApplicationConstants.ReleaseLookupTimeoutSeconds < ApplicationConstants.HttpClientTimeoutSeconds);

    /// <summary>
    /// Starts every timer already due: the lookup's deadline has passed before the index is asked.
    /// </summary>
    sealed class ExpiredTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => TimeProvider.System.CreateTimer(callback, state, TimeSpan.Zero, period);
    }
}
