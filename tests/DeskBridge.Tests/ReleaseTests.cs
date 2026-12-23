using System.Net;
using System.Security.Cryptography;
using DeskBridge.App;

namespace DeskBridge.Tests;

public sealed class ReleaseTests : IDisposable
{
    const string Url = "https://github.com/sunsangnim/desk-bridge/releases/download/v9.1.0/DeskBridge.exe";
    readonly string _dir = Directory.CreateTempSubdirectory("deskbridge-test").FullName;
    readonly byte[] _file = RandomNumberGenerator.GetBytes(300_000);

    public void Dispose() => Directory.Delete(_dir, true);

    sealed class Web(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
    }

    static ReleaseChecker Checker(Func<HttpRequestMessage, HttpResponseMessage> answer) => new(new HttpClient(new Web(answer)));
    static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    string ReleaseJson(string tag = "v9.1.0", string url = Url, string? digest = null, string asset = "DeskBridge.exe") => $$"""
        { "tag_name": "{{tag}}", "draft": false, "body": "## 바뀐 점\r\n\r\n- **팝업:** [자세히](https://example.com) `코드`",
          "assets": [ { "name": "{{asset}}", "size": {{_file.Length}}, "digest": "{{digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(_file)).ToLowerInvariant()}}", "browser_download_url": "{{url}}" } ] }
        """;

    [Fact]
    public async Task Finds_a_newer_release_with_readable_notes()
    {
        var r = await Checker(_ => Json(ReleaseJson())).FindNewerAsync("0.6.0", default);
        Assert.Equal("9.1.0", r!.Version);
        Assert.Equal(_file.Length, r.Size);
        Assert.Equal("바뀐 점\r\n\r\n• 팝업: 자세히 코드", r.Notes);
    }

    [Fact]
    public async Task Ignores_releases_that_are_not_newer_or_not_usable()
    {
        async Task Nothing(string json) => Assert.Null(await Checker(_ => Json(json)).FindNewerAsync("9.1.0", default));
        await Nothing(ReleaseJson());
        await Nothing(ReleaseJson("v9.0.9"));
        await Nothing(ReleaseJson("nightly"));
        await Nothing(ReleaseJson("v9.2.0", asset: "Source.zip"));
        await Nothing(ReleaseJson("v9.2.0", digest: ""));
        await Nothing(ReleaseJson("v9.2.0", url: "http://github.com/sunsangnim/desk-bridge/releases/download/v9.2.0/DeskBridge.exe"));
        await Nothing(ReleaseJson("v9.2.0", url: "https://example.com/DeskBridge.exe"));
        await Nothing("{}");
        await Nothing("not json");
    }

    [Fact]
    public async Task Being_offline_is_not_an_error()
    {
        Assert.Null(await Checker(_ => throw new HttpRequestException()).FindNewerAsync("0.6.0", default));
        Assert.Null(await Checker(_ => new(HttpStatusCode.Forbidden)).FindNewerAsync("0.6.0", default));
    }

    [Fact]
    public async Task Downloads_and_verifies_the_file()
    {
        var checker = Checker(q => q.RequestUri!.Host == "api.github.com" ? Json(ReleaseJson()) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(_file) });
        var release = await checker.FindNewerAsync("0.6.0", default);
        int last = 0;
        string exe = Path.Combine(_dir, "DeskBridge.exe");
        string? path = await checker.DownloadAsync(release!, exe, p => last = p, default);
        Assert.True(_file.AsSpan().SequenceEqual(File.ReadAllBytes(path!)));
        Assert.Equal(100, last);
    }

    [Theory]
    [InlineData(300_000)] // right size, wrong content
    [InlineData(1000)]    // cut short
    [InlineData(400_000)] // too long
    public async Task A_bad_download_is_thrown_away(int size)
    {
        var checker = Checker(q => q.RequestUri!.Host == "api.github.com" ? Json(ReleaseJson()) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[size]) });
        var release = await checker.FindNewerAsync("0.6.0", default);
        Assert.Null(await checker.DownloadAsync(release!, Path.Combine(_dir, "DeskBridge.exe"), _ => { }, default));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    /// <summary>Against the real GitHub. Run with DESKBRIDGE_ONLINE=1; downloads the published file.</summary>
    [Fact]
    public async Task Real_release_can_be_found_and_downloaded()
    {
        if (Environment.GetEnvironmentVariable("DESKBRIDGE_ONLINE") != "1") return;
        var checker = new ReleaseChecker();
        var release = await checker.FindNewerAsync("0.1.0", default);
        Assert.NotNull(release);
        string? path = await checker.DownloadAsync(release, Path.Combine(_dir, "DeskBridge.exe"), _ => { }, default);
        Assert.NotNull(path);
        Assert.True(Updater.SelfTest(path, release.Version, ["--data", Path.Combine(_dir, "data")]));
    }
}
