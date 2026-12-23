using System.Security.Cryptography;
using System.Text;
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

    // The private half is on the developer's PC, not on GitHub, so taking over the account is not enough to ship an update.
    const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEqYhfp401LBD5wGnyplqB18wzolKj0MZNeiJymSudJver/bkTTAMSjcsQK4qZCEzfLvJfJQxcuuuTsaWZclGHwA==";

    readonly HttpClient _http;
    readonly string _publicKey;

    public ReleaseChecker(HttpClient? http = null, string publicKey = PublicKey)
    {
        _publicKey = publicKey;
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

            JsonElement Asset(string name) => root.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("name").GetString() == name);
            var exe = Asset("DeskBridge.exe");
            var signature = Asset("DeskBridge.exe.sig");
            string digest = exe.GetProperty("digest").GetString() ?? "";
            if (!digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 7 + 64 || signature.GetProperty("size").GetInt64() > 1000) return null;
            var release = new Release(version, Plain(root.GetProperty("body").GetString() ?? ""), DownloadUrl(exe), exe.GetProperty("size").GetInt64(), Convert.FromHexString(digest.AsSpan(7)));
            byte[] signed = Convert.FromBase64String(await _http.GetStringAsync(DownloadUrl(signature), timeout.Token));
            return IsSigned(release, signed) ? release : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or CryptographicException) { return null; }
    }

    static Uri DownloadUrl(JsonElement asset)
    {
        var url = new Uri(asset.GetProperty("browser_download_url").GetString()!);
        return url.Scheme == Uri.UriSchemeHttps && url.Host == "github.com" && url.AbsolutePath.StartsWith(Downloads, StringComparison.Ordinal)
            ? url : throw new FormatException("Unexpected download address");
    }

    /// <summary>What release.ps1 signs. Covers the version, so an old signed file cannot pose as a new one.</summary>
    public static byte[] SignedText(string version, long size, byte[] sha256) =>
        Encoding.UTF8.GetBytes($"desk-bridge-release-v1|{version}|{size}|{Convert.ToHexString(sha256).ToLowerInvariant()}");

    bool IsSigned(Release r, byte[] signature)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(_publicKey), out _);
        return key.VerifyData(SignedText(r.Version, r.Size, r.Sha256), signature, HashAlgorithmName.SHA256);
    }

    /// <summary>Saves the new exe next to the current one. Null when the download failed or did not match its checksum.</summary>
    public async Task<string?> DownloadAsync(Release release, string exe, Action<int> progress, CancellationToken ct)
    {
        string? done = null;
        bool failed = false;
        var receiver = new UpdateReceiver(exe, _ => true, (_, file) => done = file, (_, _) => failed = true);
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
