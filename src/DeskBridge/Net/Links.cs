using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DeskBridge.Core;

namespace DeskBridge.Net;

static class Handshake
{
    public const int MaxFrame = 1024; // nothing larger is accepted before the peer is authenticated
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // The certificates are self-signed. Trust is decided by fingerprint right after the handshake, never by a CA.
    public static readonly RemoteCertificateValidationCallback RequireCertificate = (_, certificate, _, _) => certificate is not null;

    public static string PeerFingerprint(SslStream tls) =>
        Identity.Fingerprint(tls.RemoteCertificate ?? throw new AuthenticationException("No peer certificate"));

    public static void Tune(TcpClient tcp)
    {
        tcp.NoDelay = true;
        tcp.SendBufferSize = 128 * 1024; // keep little in flight, so input is not stuck behind an image
    }
}

/// <summary>The laptop's side: waits for the paired PC, or for a PC that knows the pairing code.</summary>
public sealed class HostLink(X509Certificate2 identity, string name, Func<string?> trustedPeer, Action<string> onPaired, IPAddress address, int port, Func<string, bool>? wantsUpdate = null)
{
    readonly TcpListener _listener = new(address, port);
    readonly SemaphoreSlim _handshakes = new(8), _sessions = new(1);
    readonly object _lock = new();
    CancellationTokenSource? _current;

    public PairingSession? Pairing { get; set; }
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public event Action<Connection>? Connected;
    public event Action? Disconnected;

    public void Start() => _listener.Start();

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(ct); }
                catch (SocketException) { await Task.Delay(500, ct); continue; }
                if (_handshakes.Wait(0)) _ = ServeAsync(tcp, ct); else tcp.Dispose();
            }
        }
        catch (OperationCanceledException) { }
        finally { _listener.Stop(); }
    }

    /// <summary>End the current session, for example after the pairing was replaced.</summary>
    public void Drop()
    {
        lock (_lock) _current?.Cancel();
    }

    async Task ServeAsync(TcpClient tcp, CancellationToken ct)
    {
        using var _ = tcp;
        try
        {
            (SslStream Tls, string PeerVersion)? session;
            try { session = await AuthenticateAsync(tcp, ct); }
            finally { _handshakes.Release(); }
            if (session is { } s) await RunSessionAsync(s.Tls, s.PeerVersion, ct);
        }
        catch (Exception e) when (e is IOException or AuthenticationException or OperationCanceledException or InvalidDataException or SocketException or ObjectDisposedException) { }
    }

    async Task<(SslStream Tls, string PeerVersion)?> AuthenticateAsync(TcpClient tcp, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Handshake.Timeout);
        Handshake.Tune(tcp);
        var tls = new SslStream(tcp.GetStream());
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = identity,
            ClientCertificateRequired = true,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = Handshake.RequireCertificate,
        }, timeout.Token);

        string peer = Handshake.PeerFingerprint(tls), self = Identity.Fingerprint(identity);
        if (await Connection.ReadFrameAsync(tls, Handshake.MaxFrame, timeout.Token) is not Hello hello) return null;
        if (!hello.Pairing)
        {
            if (peer != trustedPeer()) return null;
            await Connection.WriteFrameAsync(tls, new Welcome(wantsUpdate?.Invoke(hello.Version) ?? false, AppVersion.Text), timeout.Token);
            return (tls, hello.Version);
        }

        if (await Connection.ReadFrameAsync(tls, Handshake.MaxFrame, timeout.Token) is not PairProof proof) return null;
        if (Pairing is not { } pairing || !pairing.TryVerify(proof.Proof, peer, self)) return null;
        onPaired(peer);
        Drop();
        var reply = Net.Pairing.Proof(pairing.Code, Net.Pairing.LaptopRole, peer, self);
        await Connection.WriteFrameAsync(tls, new PairProof(reply, name), timeout.Token);
        await tls.ShutdownAsync();
        return null; // the PC connects again as a paired device
    }

    async Task RunSessionAsync(SslStream tls, string peerVersion, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_lock)
        {
            // Checked again under the lock Drop() takes: a re-pairing since the handshake must not leave this session alive.
            if (Handshake.PeerFingerprint(tls) != trustedPeer()) return;
            _current?.Cancel(); // the newest connection wins: the old one is usually a dead leftover
            _current = cts;
        }
        try
        {
            await _sessions.WaitAsync(cts.Token);
            try
            {
                var connection = new Connection(tls) { PeerVersion = peerVersion };
                Connected?.Invoke(connection);
                try { await connection.RunAsync(cts.Token); }
                finally { Disconnected?.Invoke(); }
            }
            finally { _sessions.Release(); }
        }
        finally
        {
            lock (_lock) if (_current == cts) _current = null;
        }
    }
}

/// <summary>The PC's side: finds the laptop and keeps the connection up.</summary>
public sealed class ClientLink(X509Certificate2 identity, Func<(string[] Hosts, string Fingerprint)?> peer, int port)
{
    public event Action<Connection>? Connected;
    public event Action? Disconnected;

    readonly object _lock = new();
    CancellationTokenSource? _current;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                // Registered before reading the peer, so Drop() always reaches an attempt that uses the old one.
                lock (_lock) _current = cts;
                try { await TryPeerAsync(cts.Token); }
                finally { lock (_lock) _current = null; }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(2), ct); }
            catch (OperationCanceledException) { }
        }
    }

    /// <summary>End the current connection or attempt. Call after changing the paired laptop.</summary>
    public void Drop()
    {
        lock (_lock) _current?.Cancel();
    }

    async Task TryPeerAsync(CancellationToken ct)
    {
        if (peer() is not { } target) return;
        foreach (string host in target.Hosts)
        {
            try
            {
                var connection = await ConnectAsync(host, port, target.Fingerprint, identity, ct);
                if (peer()?.Fingerprint != target.Fingerprint)
                {
                    await connection.CloseAsync();
                    return;
                }
                Connected?.Invoke(connection);
                try { await connection.RunAsync(ct); }
                finally { Disconnected?.Invoke(); }
                return;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException) { }
        }
    }

    /// <exception cref="IOException">Unreachable, or not the paired laptop.</exception>
    public static async Task<Connection> ConnectAsync(string host, int port, string fingerprint, X509Certificate2 identity, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Handshake.Timeout);
        var tls = await OpenAsync(host, port, identity, timeout.Token);
        try
        {
            if (Handshake.PeerFingerprint(tls) != fingerprint) throw new IOException("Not the paired laptop");
            await Connection.WriteFrameAsync(tls, new Hello(false, AppVersion.Text), timeout.Token);
            if (await Connection.ReadFrameAsync(tls, Handshake.MaxFrame, timeout.Token) is not Welcome welcome) throw new IOException("Unexpected reply");
            return new Connection(tls) { PeerWantsUpdate = welcome.WantsUpdate, PeerVersion = welcome.Version };
        }
        catch (Exception e)
        {
            await tls.DisposeAsync();
            if (e is InvalidDataException) throw new IOException("Unexpected reply", e);
            throw;
        }
    }

    /// <exception cref="PairingException">The message is ready to show to the user.</exception>
    public static async Task<(string Fingerprint, string Name)> PairAsync(string host, int port, string code, X509Certificate2 identity, string name, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Handshake.Timeout);
        SslStream tls;
        try { tls = await OpenAsync(host, port, identity, timeout.Token); }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            throw new PairingException("노트북에 연결할 수 없어요. 주소가 맞는지, 두 기기가 같은 공유기에 있는지, 노트북 네트워크가 '개인'으로 설정됐는지 확인해 주세요.");
        }

        await using (tls)
        {
            try
            {
                string self = Identity.Fingerprint(identity), peer = Handshake.PeerFingerprint(tls);
                await Connection.WriteFrameAsync(tls, new Hello(true), timeout.Token);
                await Connection.WriteFrameAsync(tls, new PairProof(Pairing.Proof(code, Pairing.PcRole, self, peer), name), timeout.Token);
                if (await Connection.ReadFrameAsync(tls, Handshake.MaxFrame, timeout.Token) is PairProof reply &&
                    CryptographicOperations.FixedTimeEquals(reply.Proof, Pairing.Proof(code, Pairing.LaptopRole, self, peer)))
                    return (peer, reply.Name);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException) { }
        }
        throw new PairingException("코드가 맞지 않거나 만료됐어요. 노트북에서 새 코드를 만들어 다시 입력해 주세요.");
    }

    static async Task<SslStream> OpenAsync(string host, int port, X509Certificate2 identity, CancellationToken ct)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port, ct);
            Handshake.Tune(tcp);
            var tls = new SslStream(tcp.GetStream()); // closing it closes the socket too
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "desk-bridge",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                LocalCertificateSelectionCallback = (_, _, _, _, _) => identity,
                RemoteCertificateValidationCallback = Handshake.RequireCertificate,
            }, ct);
            return tls;
        }
        catch (Exception e)
        {
            tcp.Dispose();
            if (e is SocketException or AuthenticationException or ArgumentException) throw new IOException("Connection failed", e);
            throw;
        }
    }
}
