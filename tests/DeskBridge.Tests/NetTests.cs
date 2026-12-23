using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using DeskBridge.Core;
using DeskBridge.Net;

namespace DeskBridge.Tests;

public sealed class NetTests : IDisposable
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    readonly string _dir = Directory.CreateTempSubdirectory("deskbridge-test").FullName;
    readonly CancellationTokenSource _cts = new(TimeSpan.FromSeconds(30));
    readonly Clock _clock = new();
    readonly X509Certificate2 _pc, _laptop, _stranger;
    readonly HostLink _host;
    string? _hostTrusts;

    public NetTests()
    {
        _pc = Identity.LoadOrCreate(Path.Combine(_dir, "pc"));
        _laptop = Identity.LoadOrCreate(Path.Combine(_dir, "laptop"));
        _stranger = Identity.LoadOrCreate(Path.Combine(_dir, "stranger"));
        _host = new HostLink(_laptop, "노트북", () => _hostTrusts, fp => _hostTrusts = fp, IPAddress.Loopback, 0);
        _host.Start();
        _ = _host.RunAsync(_cts.Token);
    }

    public void Dispose()
    {
        _cts.Cancel();
        foreach (var c in new[] { _pc, _laptop, _stranger }) c.Dispose();
        Directory.Delete(_dir, true);
    }

    Task<(string Fingerprint, string Name)> Pair(string code) =>
        ClientLink.PairAsync("127.0.0.1", _host.Port, code, _pc, "컴퓨터", _cts.Token);

    [Fact]
    public void Identity_is_stable_and_not_stored_in_the_clear()
    {
        using var again = Identity.LoadOrCreate(Path.Combine(_dir, "pc"));
        Assert.Equal(Identity.Fingerprint(_pc), Identity.Fingerprint(again));
        var stored = File.ReadAllBytes(Directory.GetFiles(Path.Combine(_dir, "pc")).Single());
        Assert.ThrowsAny<Exception>(() => new X509Certificate2(stored));
    }

    [Fact]
    public async Task Pairing_pins_both_sides_then_connects()
    {
        _host.Pairing = new PairingSession(_clock);
        var (fp, name) = await Pair(_host.Pairing.Code.ToLowerInvariant());
        Assert.Equal(Identity.Fingerprint(_laptop), fp);
        Assert.Equal("노트북", name);
        Assert.Equal(Identity.Fingerprint(_pc), _hostTrusts);

        var fromPc = new TaskCompletionSource<Message>();
        var clip = new TaskCompletionSource<byte[]>();
        _host.Connected += c =>
        {
            c.Received += m => fromPc.TrySetResult(m);
            c.SendClip(ClipKind.Image, new byte[300_000]);
        };
        var conn = await ClientLink.ConnectAsync("127.0.0.1", _host.Port, fp, _pc, _cts.Token);
        conn.ClipReceived += (_, data) => clip.TrySetResult(data);
        _ = conn.RunAsync(_cts.Token);
        conn.Send(new MouseMove(1, 2));
        Assert.Equal(new MouseMove(1, 2), await fromPc.Task.WaitAsync(_cts.Token));
        Assert.Equal(300_000, (await clip.Task.WaitAsync(_cts.Token)).Length);
    }

    [Fact]
    public async Task Wrong_code_fails_and_five_failures_burn_the_code()
    {
        _host.Pairing = new PairingSession(_clock);
        string code = _host.Pairing.Code;
        for (int i = 0; i < 5; i++) await Assert.ThrowsAsync<PairingException>(() => Pair("AAAA-AAAA-AAAA-AAAA"));
        await Assert.ThrowsAsync<PairingException>(() => Pair(code));
        Assert.Null(_hostTrusts);
    }

    [Fact]
    public async Task Code_expires_and_works_only_once()
    {
        _host.Pairing = new PairingSession(_clock);
        _clock.Now += TimeSpan.FromMinutes(5.1);
        await Assert.ThrowsAsync<PairingException>(() => Pair(_host.Pairing.Code));

        _host.Pairing = new PairingSession(_clock);
        await Pair(_host.Pairing.Code);
        await Assert.ThrowsAsync<PairingException>(() => Pair(_host.Pairing.Code));
    }

    [Fact]
    public async Task Pairing_is_refused_when_not_offered() =>
        await Assert.ThrowsAsync<PairingException>(() => Pair("AAAA-AAAA-AAAA-AAAA"));

    [Fact]
    public async Task Unknown_certificates_are_refused_both_ways()
    {
        _hostTrusts = Identity.Fingerprint(_pc);
        string laptop = Identity.Fingerprint(_laptop);
        await Assert.ThrowsAnyAsync<IOException>(() => ClientLink.ConnectAsync("127.0.0.1", _host.Port, laptop, _stranger, _cts.Token));
        await Assert.ThrowsAnyAsync<IOException>(() => ClientLink.ConnectAsync("127.0.0.1", _host.Port, Identity.Fingerprint(_stranger), _pc, _cts.Token));
    }

    [Fact]
    public async Task A_new_connection_replaces_the_old_one_in_order()
    {
        _hostTrusts = Identity.Fingerprint(_pc);
        var events = new List<string>();
        var second = new TaskCompletionSource();
        _host.Connected += _ => { lock (events) { events.Add("up"); if (events.Count == 3) second.SetResult(); } };
        _host.Disconnected += () => { lock (events) events.Add("down"); };
        for (int i = 0; i < 2; i++)
        {
            var c = await ClientLink.ConnectAsync("127.0.0.1", _host.Port, Identity.Fingerprint(_laptop), _pc, _cts.Token);
            _ = c.RunAsync(_cts.Token);
        }
        await second.Task.WaitAsync(_cts.Token);
        lock (events) Assert.Equal(["up", "down", "up"], events);
    }

    [Fact]
    public async Task Silent_peer_is_dropped()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var silent = await listener.AcceptTcpClientAsync();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await new Connection(client.GetStream()).RunAsync(_cts.Token).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.InRange(watch.Elapsed.TotalSeconds, 2.5, 6);
    }

    /// <summary>Holds the first write until released, and never has anything to read.</summary>
    sealed class SlowStream : MemoryStream
    {
        public readonly TaskCompletionSource Started = new(), Release = new();
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken ct = default)
        {
            Started.TrySetResult();
            await Release.Task;
            Write(b.Span);
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    [Fact]
    public async Task Input_overtakes_a_large_image()
    {
        var stream = new SlowStream();
        var conn = new Connection(stream);
        conn.SendClip(ClipKind.Image, new byte[5_000_000]);
        var run = conn.RunAsync(_cts.Token);
        await stream.Started.Task;
        conn.Send(new MouseMove(1, 1));
        stream.Release.SetResult();
        await run; // ends by the 3 second timeout
        var frames = new MemoryStream(stream.ToArray());
        int before = 0;
        while (await Connection.ReadFrameAsync(frames, Connection.MaxFrame, default) is not MouseMove) before++;
        Assert.InRange(before, 1, 3);
    }

    [Fact]
    public void Assembler_rejects_bad_chunks_and_accepts_a_replacement()
    {
        var a = new ClipAssembler();
        Assert.Null(a.Add(new ClipChunk(ClipKind.Text, 1, 4, 0, [1, 2])));
        Assert.Equal([9, 8], a.Add(new ClipChunk(ClipKind.Text, 2, 2, 0, [9, 8])));
        Assert.Null(a.Add(new ClipChunk(ClipKind.Text, 1, 4, 2, [3, 4])));
        Assert.Null(a.Add(new ClipChunk(ClipKind.Text, 3, ClipAssembler.MaxBytes + 1, 0, [1])));
        Assert.Null(a.Add(new ClipChunk(ClipKind.Text, 4, 1, 0, [1, 2])));
    }
}
