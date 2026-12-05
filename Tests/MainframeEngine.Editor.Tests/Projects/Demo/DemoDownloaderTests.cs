using System.Net;
using MainframeEngine.Editor.Tests.Updates;

namespace MainframeEngine.Editor.Tests.Projects.Demo;

public sealed class DemoDownloaderTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "mf-demo-dl-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private byte[] ValidZip() => File.ReadAllBytes(DemoZips.Write(Path.Combine(_directory, "demo.zip"), DemoZips.ValidProject()));

    private DemoDownloadRequest Request() => new(Path.Combine(_directory, "projects"), "MainframeEngine.Demo", "/engine");

    private string Downloads => Path.Combine(_directory, "downloads");

    [Fact]
    public async Task DownloadExtractsRewritesAndReportsProgress()
    {
        Directory.CreateDirectory(Request().ParentDirectory);
        var handler = StubHandler.Bytes(ValidZip());
        var progress = new SyncProgress();
        var destination = await new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads)
            .DownloadAsync(Request(), progress, TestContext.Current.CancellationToken);

        Assert.Equal(Request().Destination, destination);
        Assert.True(File.Exists(Path.Combine(destination, "project.mfproj")));
        // The engine path is written resolved ("/engine" is D:\engine on Windows).
        Assert.Contains($"<MainframeEnginePath>{GameProjectLayout.RealPath("/engine")}</MainframeEnginePath>",
            File.ReadAllText(Path.Combine(destination, "Directory.Build.props")));
        Assert.Equal(DemoRelease.AssetUrl("1.2.3"), handler.Requests.Single().RequestUri);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Downloads));
        Assert.NotEmpty(progress.Values);
        Assert.Equal(1.0, progress.Values[^1]);
        Assert.Equal([Request().Destination], Directory.EnumerateFileSystemEntries(Request().ParentDirectory)); // staging folder gone
    }

    [Fact]
    public async Task TheForestDownloadsTheForestAsset()
    {
        var handler = StubHandler.Bytes(ValidZip());
        await new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads, ExampleProject.Forest)
            .DownloadAsync(Request(), ct: TestContext.Current.CancellationToken);
        Assert.Equal(DemoRelease.AssetUrl("1.2.3", ExampleProject.Forest), handler.Requests.Single().RequestUri);
    }

    /// <summary>A <c>releases/latest</c> answer for <paramref name="tag"/> with these asset names (each in its example's repository).</summary>
    private static string LatestRelease(string tag, params string[] assets)
    {
        var entries = assets.Select(name =>
            $"{{ \"name\": \"{name}\", \"size\": 1000, \"browser_download_url\": \"{DemoRelease.ReleasesBaseUrl(ExampleOf(name))}/download/{tag}/{name}\" }}");
        return $"{{ \"tag_name\": \"{tag}\", \"html_url\": \"{DemoRelease.ReleasesBaseUrl(ExampleOf(assets.FirstOrDefault() ?? ""))}/tag/{tag}\", \"assets\": [ {string.Join(", ", entries)} ] }}";

        static ExampleProject ExampleOf(string asset) =>
            ExampleProject.All.FirstOrDefault(e => asset.StartsWith(e.AssetName + "-", StringComparison.Ordinal)) ?? ExampleProject.Demo;
    }

    /// <summary>Answers any repository's release feed with <paramref name="latestJson"/> and anything else with <paramref name="zip"/>.</summary>
    private static StubHandler FeedThenZip(string latestJson, byte[] zip) =>
        new(request => request.RequestUri!.AbsolutePath.EndsWith("/releases/latest", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(latestJson) }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });

    [Theory]
    [InlineData("0.0.0-dev")]
    [InlineData("1.5.0-rc.1")]
    public async Task DevelopmentBuildsDownloadTheLatestReleasesVersionedZip(string editorVersion)
    {
        var handler = FeedThenZip(LatestRelease("v1.1.2", "MainframeEngine.Forest-v1.1.2.zip", "MainframeEngine.Neon-v1.1.2.zip"), ValidZip());
        await new DemoDownloader(new HttpClient(handler), editorVersion, Downloads, ExampleProject.Forest)
            .DownloadAsync(Request(), ct: TestContext.Current.CancellationToken);
        Assert.Equal([DemoRelease.LatestReleaseUri(ExampleProject.Forest), DemoRelease.AssetUrl("1.1.2", ExampleProject.Forest)],
            handler.Requests.Select(r => r.RequestUri));
    }

    [Fact]
    public async Task ALatestReleaseWithoutTheExampleSaysSo()
    {
        var handler = FeedThenZip(LatestRelease("v1.1.2", "MainframeEngine.Demo.zip"), ValidZip());
        var error = await Assert.ThrowsAsync<DemoDownloadException>(() =>
            new DemoDownloader(new HttpClient(handler), DemoRelease.DevelopmentVersion, Downloads).DownloadAsync(Request(), ct: TestContext.Current.CancellationToken));
        Assert.Contains("v1.1.2", error.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests); // never guesses an unversioned asset
        Assert.False(Directory.Exists(Request().ParentDirectory));
    }

    [Fact]
    public async Task AReleaseFeedFailureIsADownloadFailure()
    {
        var error = await Assert.ThrowsAsync<DemoDownloadException>(() =>
            new DemoDownloader(new HttpClient(StubHandler.Status(HttpStatusCode.TooManyRequests)), DemoRelease.DevelopmentVersion, Downloads)
                .DownloadAsync(Request(), ct: TestContext.Current.CancellationToken));
        Assert.Contains("rate limit", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreatesMissingParentDirectory()
    {
        var destination = await new DemoDownloader(new HttpClient(StubHandler.Bytes(ValidZip())), "1.2.3", Downloads)
            .DownloadAsync(Request(), ct: TestContext.Current.CancellationToken);
        Assert.True(File.Exists(Path.Combine(destination, "project.mfproj")));
    }

    [Fact]
    public async Task NonEmptyDestinationFailsAndLeavesNoStagingFolder()
    {
        Directory.CreateDirectory(Request().Destination);
        File.WriteAllText(Path.Combine(Request().Destination, "keep.txt"), "x");
        await Assert.ThrowsAsync<DemoDownloadException>(() =>
            new DemoDownloader(new HttpClient(StubHandler.Bytes(ValidZip())), "1.2.3", Downloads).DownloadAsync(Request(), ct: TestContext.Current.CancellationToken));
        Assert.Equal([Request().Destination], Directory.EnumerateFileSystemEntries(Request().ParentDirectory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Downloads));
    }

    [Fact]
    public async Task ConnectionDroppedMidBodyReportsAnInterruptedDownload()
    {
        Directory.CreateDirectory(Request().ParentDirectory);
        var body = new FailingStream(ValidZip(), afterBytes: 16);
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        var error = await Assert.ThrowsAsync<DemoDownloadException>(() =>
            new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads).DownloadAsync(Request(), ct: TestContext.Current.CancellationToken));
        Assert.Contains("interrupted", error.Message);
        Assert.False(Directory.Exists(Request().Destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Downloads));
    }

    [Fact]
    public async Task NotFoundSaysThereIsNoDemoForThisVersion()
    {
        Directory.CreateDirectory(Request().ParentDirectory);
        var handler = StubHandler.Status(HttpStatusCode.NotFound);
        var error = await Assert.ThrowsAsync<DemoDownloadException>(() =>
            new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads).DownloadAsync(Request(), ct: TestContext.Current.CancellationToken));
        Assert.Contains("1.2.3", error.Message);
        Assert.False(Directory.Exists(Request().Destination));
    }

    [Fact]
    public async Task CancellingWhileWaitingForHeadersCleansUp()
    {
        Directory.CreateDirectory(Request().ParentDirectory);
        var handler = new StubHandler(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; });
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads).DownloadAsync(Request(), ct: cancel.Token));
        Assert.False(Directory.Exists(Request().Destination));
        Assert.True(!Directory.Exists(Downloads) || !Directory.EnumerateFileSystemEntries(Downloads).Any());
    }

    [Fact]
    public async Task CancellingCleansUp()
    {
        Directory.CreateDirectory(Request().ParentDirectory);
        using var cancel = new CancellationTokenSource();
        var body = new SlowStream(ValidZip(), afterBytes: 16, onPause: cancel.Cancel);
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads).DownloadAsync(Request(), ct: cancel.Token));
        Assert.False(Directory.Exists(Request().Destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Downloads));
    }

    [Fact]
    public async Task InvalidArchiveLeavesNothingBehind()
    {
        Directory.CreateDirectory(Request().ParentDirectory);
        var handler = StubHandler.Bytes("not a zip"u8.ToArray());
        await Assert.ThrowsAsync<DemoDownloadException>(() =>
            new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads).DownloadAsync(Request(), ct: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(Request().Destination));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Downloads));
    }

    [Fact]
    public async Task FailureRemovesTheParentFoldersItCreated()
    {
        var request = new DemoDownloadRequest(Path.Combine(_directory, "new", "deeper"), "MainframeEngine.Demo", "/engine");
        await Assert.ThrowsAsync<DemoDownloadException>(() =>
            new DemoDownloader(new HttpClient(StubHandler.Status(HttpStatusCode.NotFound)), "1.2.3", Downloads).DownloadAsync(request, ct: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(Path.Combine(_directory, "new")));
        Assert.True(Directory.Exists(_directory));
    }

    [Fact]
    public async Task CancellingRemovesAParentFolderItCreated()
    {
        using var cancel = new CancellationTokenSource();
        var body = new SlowStream(ValidZip(), afterBytes: 16, onPause: cancel.Cancel);
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads).DownloadAsync(Request(), ct: cancel.Token));
        Assert.False(Directory.Exists(Request().ParentDirectory));
    }

    [Fact]
    public async Task FailureKeepsAnExistingParentFolder()
    {
        Directory.CreateDirectory(Request().ParentDirectory);
        await Assert.ThrowsAsync<DemoDownloadException>(() =>
            new DemoDownloader(new HttpClient(StubHandler.Status(HttpStatusCode.NotFound)), "1.2.3", Downloads).DownloadAsync(Request(), ct: TestContext.Current.CancellationToken));
        Assert.True(Directory.Exists(Request().ParentDirectory));
    }

    [Fact]
    public async Task AnIoErrorDuringACancelledReadIsACancellationNotAnInterruption()
    {
        Directory.CreateDirectory(Request().ParentDirectory);
        using var cancel = new CancellationTokenSource();
        var body = new CancelThenFailStream(ValidZip(), afterBytes: 16, cancel.Cancel);
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DemoDownloader(new HttpClient(handler), "1.2.3", Downloads).DownloadAsync(Request(), ct: cancel.Token));
    }

    /// <summary>Returns <paramref name="afterBytes"/> bytes, then cancels and fails with an IOException (a cancelled socket read).</summary>
    private sealed class CancelThenFailStream(byte[] data, int afterBytes, Action cancel) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < afterBytes)
                return base.ReadAsync(buffer[..(int)Math.Min(buffer.Length, afterBytes - Position)], cancellationToken);
            cancel();
            throw new IOException("read aborted");
        }
    }

    private sealed class SyncProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }

    /// <summary>Returns <paramref name="afterBytes"/> bytes, then fails like a dropped connection.</summary>
    private sealed class FailingStream(byte[] data, int afterBytes) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position >= afterBytes
                ? throw new IOException("connection reset")
                : base.ReadAsync(buffer[..(int)Math.Min(buffer.Length, afterBytes - Position)], cancellationToken);
    }

    /// <summary>Returns <paramref name="afterBytes"/> bytes, calls <paramref name="onPause"/>, then honours cancellation.</summary>
    private sealed class SlowStream(byte[] data, int afterBytes, Action onPause) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position >= afterBytes)
            {
                onPause();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await base.ReadAsync(buffer[..(int)Math.Min(buffer.Length, afterBytes - Position)], cancellationToken);
        }
    }
}
