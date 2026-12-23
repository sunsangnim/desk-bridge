using System.Text.Json;
using System.Text.RegularExpressions;
using DeskBridge.Core;

namespace DeskBridge.App;

public sealed record Release(string Version, string Notes, Uri Url, long Size, byte[] Sha256);

/// <summary>Looks for new releases on GitHub. Sends nothing about this device.</summary>
public sealed partial class ReleaseChecker
{
    const string Latest = "https://api.github.com/repos/sunsangnim/desk-bridge/releases/latest";
    const string Downloads = "/sunsangnim/desk-bridge/releases/download/";

    readonly HttpClient _http;

    public ReleaseChecker(HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DeskBridge"); // GitHub requires a name
    }

    /// <summary>Null when there is nothing newer, or when it could not be checked.</summary>
    public async Task<Release?> FindNewerAsync(string own, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var json = JsonDocument.Parse(await _http.GetStringAsync(Latest, timeout.Token));
            var root = json.RootElement;
            string version = root.GetProperty("tag_name").GetString()!.TrimStart('v');
            if (!Updater.IsWanted(version, own, null)) return null;

            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != "DeskBridge.exe") continue;
                var url = new Uri(asset.GetProperty("browser_download_url").GetString()!);
                string digest = asset.GetProperty("digest").GetString() ?? "";
                if (url.Scheme != Uri.UriSchemeHttps || url.Host != "github.com" || !url.AbsolutePath.StartsWith(Downloads, StringComparison.Ordinal)) return null;
                if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 7 + 64) return null;
                return new Release(version, Plain(root.GetProperty("body").GetString() ?? ""), url, asset.GetProperty("size").GetInt64(), Convert.FromHexString(digest.AsSpan(7)));
            }
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>Saves the new exe next to the current one. Null when the download failed or did not match its checksum.</summary>
    public async Task<string?> DownloadAsync(Release release, string exe, Action<int> progress, CancellationToken ct)
    {
        string? done = null;
        bool failed = false;
        var receiver = new UpdateReceiver(exe, _ => true, (_, file) => done = file, _ => failed = true);
        try
        {
            using var response = await _http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            receiver.Handle(new UpdateBegin(release.Version, release.Size, release.Sha256));
            var buffer = new byte[128 * 1024];
            long total = 0;
            int shown = -1;
            while (!failed)
            {
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stall.CancelAfter(TimeSpan.FromSeconds(30));
                int read = await body.ReadAsync(buffer, stall.Token);
                if (read == 0) break;
                if (done is not null) // more data than announced
                {
                    Updater.TryDelete(done);
                    return null;
                }
                receiver.Handle(new UpdateChunk(buffer[..read]));
                total += read;
                int percent = (int)(total * 100 / release.Size);
                if (percent != shown) progress(shown = percent);
            }
            return failed ? null : done;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            if (done is not null) Updater.TryDelete(done);
            return null;
        }
        finally { receiver.Reset(); }
    }

    /// <summary>Release notes without the Markdown marks.</summary>
    static string Plain(string markdown)
    {
        string text = Link().Replace(markdown.ReplaceLineEndings("\n"), "$1");
        text = Heading().Replace(text, "");
        text = Bullet().Replace(text, "• ");
        return text.Replace("**", "").Replace("`", "").Trim().ReplaceLineEndings("\r\n");
    }

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")] private static partial Regex Link();
    [GeneratedRegex(@"^#+[ \t]*", RegexOptions.Multiline)] private static partial Regex Heading();
    [GeneratedRegex(@"^[ \t]*[-*][ \t]+", RegexOptions.Multiline)] private static partial Regex Bullet();
}
