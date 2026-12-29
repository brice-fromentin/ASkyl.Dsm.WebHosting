using System.Collections.Concurrent;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;

/// <summary>
/// Reads what a hosted site can put in its own folder: a hostile one must not hold the interface up.
/// </summary>
[Trait("Category", "FileSystem")]
public sealed class SiteFileTests : IDisposable
{
    /// <summary>
    /// As a circuit's page: one thread runs everything, and is waiting for the result.
    /// </summary>
    sealed class OneThread : SynchronizationContext
    {
        public ConcurrentQueue<SendOrPostCallback> Posted { get; } = [];

        public override void Post(SendOrPostCallback d, object? state) => Posted.Enqueue(d);
    }

    readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("adwh-site-file-");

    string PathOf(string name) => Path.Combine(_folder.FullName, name);

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task ReadAllText_ReturnsToAPageThatWaitsForIt()
    {
        // It came back on the page's own thread, which was waiting: adding a site hung for ever, and no test saw it
        File.WriteAllText(PathOf("a.json"), "é{}");
        var page = new OneThread();
        string? text = null;

        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(page);
            text = SiteFile.ReadAllText(PathOf("a.json"), 100);
        })
        { IsBackground = true };
        thread.Start();

        await Task.Run(() => Assert.True(thread.Join(TimeSpan.FromSeconds(4))));
        Assert.Equal("é{}", text);
        Assert.Empty(page.Posted);
    }

    [Fact]
    public async Task ANamedPipe_InPlaceOfAFile_IsGivenUp()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        PosixCalls.CreateNamedPipe(PathOf("App.dll"));

        await Assert.ThrowsAsync<IOException>(() => SiteFile.CheckReadableAsync(PathOf("App.dll")));

        // Lets the blocked open go
        File.WriteAllText(PathOf("App.dll"), String.Empty);
    }

    [Fact]
    public void AnEndlessFile_IsNotReadWhole()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.CreateSymbolicLink(PathOf("a.json"), "/dev/zero");

        Assert.Throws<IOException>(() => SiteFile.ReadAllText(PathOf("a.json"), 1000));
    }

    [Fact]
    public async Task AMissingFile_IsSaidMissing()
        => await Assert.ThrowsAsync<FileNotFoundException>(() => SiteFile.CheckReadableAsync(PathOf("missing.dll")));
}
