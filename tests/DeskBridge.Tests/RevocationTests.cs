using System.Net;
using System.Security.Cryptography.X509Certificates;
using DeskBridge.Net;

namespace DeskBridge.Tests;

/// <summary>Pairing with a new device must end trust in the old one, even mid-connection.</summary>
public sealed class RevocationTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("deskbridge-test").FullName;
    readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(20));
    readonly X509Certificate2 _pc, _laptop;

    public RevocationTests()
    {
        _pc = Identity.LoadOrCreate(Path.Combine(_dir, "pc"));
        _laptop = Identity.LoadOrCreate(Path.Combine(_dir, "laptop"));
    }

    public void Dispose()
    {
        _cts.Cancel();
        _pc.Dispose();
        _laptop.Dispose();
        Directory.Delete(_dir, true);
    }

    HostLink Host(Func<string?> trusted)
    {
        var host = new HostLink(_laptop, "노트북", trusted, _ => { }, IPAddress.Loopback, 0);
        host.Start();
        _ = host.RunAsync(_cts.Token);
        return host;
    }

    [Fact]
    public async Task Host_rejects_a_peer_revoked_during_the_handshake()
    {
        int checks = 0;
        var host = Host(() => Interlocked.Increment(ref checks) == 1 ? Identity.Fingerprint(_pc) : "someone else");
        bool connected = false;
        host.Connected += _ => connected = true;
        var connection = await ClientLink.ConnectAsync("127.0.0.1", host.Port, Identity.Fingerprint(_laptop), _pc, _cts.Token);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await connection.RunAsync(_cts.Token);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), "the host should close at once");
        Assert.False(connected);
    }

    [Fact]
    public async Task Client_drops_the_old_laptop_when_the_pairing_changes()
    {
        var host = Host(() => Identity.Fingerprint(_pc));
        string trusted = Identity.Fingerprint(_laptop);
        int ups = 0;
        TaskCompletionSource up = new(), down = new();
        var link = new ClientLink(_pc, () => (["127.0.0.1"], trusted), host.Port);
        link.Connected += _ => { ups++; up.TrySetResult(); };
        link.Disconnected += () => down.TrySetResult();
        _ = link.RunAsync(_cts.Token);
        await up.Task.WaitAsync(_cts.Token);
        trusted = "a new laptop";
        link.Drop();
        await down.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(2500); // past one reconnect attempt
        Assert.Equal(1, ups);
    }

    [Fact]
    public async Task Client_rejects_a_laptop_revoked_while_connecting()
    {
        var host = Host(() => Identity.Fingerprint(_pc));
        int checks = 0;
        bool connected = false;
        var link = new ClientLink(_pc, () => (["127.0.0.1"], Interlocked.Increment(ref checks) == 1 ? Identity.Fingerprint(_laptop) : "a new laptop"), host.Port);
        link.Connected += _ => connected = true;
        _ = link.RunAsync(_cts.Token);
        await Task.Delay(1500);
        Assert.True(checks >= 2);
        Assert.False(connected);
    }
}
