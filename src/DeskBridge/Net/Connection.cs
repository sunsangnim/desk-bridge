using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using DeskBridge.Core;

namespace DeskBridge.Net;

/// <summary>Puts clipboard pieces back together. Only the newest transfer is kept.</summary>
public sealed class ClipAssembler
{
    public const int MaxBytes = 20 * 1024 * 1024;
    byte[]? _buffer;
    int _id, _filled;

    public byte[]? Add(ClipChunk c)
    {
        if (c.Offset == 0)
        {
            _buffer = c.Total is > 0 and <= MaxBytes ? new byte[c.Total] : null;
            (_id, _filled) = (c.Id, 0);
        }
        if (_buffer is null || c.Id != _id) return null;
        if (c.Offset != _filled || c.Data.Length > _buffer.Length - _filled)
        {
            _buffer = null;
            return null;
        }
        c.Data.CopyTo(_buffer, _filled);
        _filled += c.Data.Length;
        if (_filled < _buffer.Length) return null;
        var done = _buffer;
        _buffer = null;
        return done;
    }
}

/// <summary>
/// Message exchange over an authenticated stream. Send never blocks, so it is safe in an input hook.
/// Input always goes ahead of clipboard data.
/// </summary>
public sealed class Connection(Stream stream)
{
    const int ChunkSize = 32 * 1024;
    public const int MaxFrame = ChunkSize + 64;
    static readonly TimeSpan HeartbeatEvery = TimeSpan.FromSeconds(1), Timeout = TimeSpan.FromSeconds(3);
    static readonly TimeSpan MoveEvery = TimeSpan.FromMilliseconds(4); // a 1000 Hz mouse would flood Wi-Fi with tiny packets

    readonly ConcurrentQueue<Message> _urgent = new();
    readonly SemaphoreSlim _signal = new(0);
    readonly ClipAssembler _assembler = new();
    readonly object _clipLock = new();
    (ClipKind Kind, int Id, byte[] Data, int Offset)? _clip;
    int _clipId;

    Stream? _update; // the exe being sent to the laptop

    /// <summary>The laptop asked for this PC's version when it connected.</summary>
    public bool PeerWantsUpdate { get; init; }

    /// <summary>Empty for versions that did not say.</summary>
    public string PeerVersion { get; init; } = "";
    public bool PeerTakesFiles => Version.TryParse(PeerVersion, out var version) && version >= new Version(0, 7, 0);

    /// <summary>Whether files dropped on the edge can go to the peer's downloads folder.</summary>
    public bool PeerTakesDrops => Version.TryParse(PeerVersion, out var version) && version >= new Version(0, 9, 0);

    sealed class FileTransfer(bool dropped)
    {
        public readonly bool Dropped = dropped;
        public readonly Channel<Message> Queue = Channel.CreateBounded<Message>(32);
        public readonly CancellationTokenSource Stop = new();
        public bool Started;
    }

    readonly List<FileTransfer> _files = []; // sent one after another

    public event Action<Message>? Received;
    public event Action<ClipKind, byte[]>? ClipReceived;

    readonly object _sendLock = new();
    int _dx, _dy; // movement held back to be merged
    long _lastMove;
    int _awake; // odd while keeping awake; changes on every switch, so an old loop knows to stop
    volatile bool _closed;

    /// <summary>
    /// Keeps a steady trickle of traffic while the laptop is being controlled. Without it, Wi-Fi power saving
    /// puts the laptop's radio to sleep between movements and the cursor lags by up to 100 ms.
    /// </summary>
    public bool KeepAwake
    {
        set
        {
            lock (_sendLock)
            {
                if (value == (_awake % 2 == 1)) return;
                _awake++;
                if (value) _ = KeepAwakeLoop(_awake);
            }
            _signal.Release(); // an update may have been waiting
        }
    }

    async Task KeepAwakeLoop(int turn)
    {
        while (true)
        {
            await Task.Delay(10).ConfigureAwait(false); // about 15 ms in practice
            lock (_sendLock) if (_awake != turn || _closed) return;
            Send(new Heartbeat()); // also pushes out held movement
        }
    }

    public void Send(Message message)
    {
        lock (_sendLock)
        {
            if (message is MouseMove move)
            {
                _dx += move.Dx;
                _dy += move.Dy;
                if (Stopwatch.GetElapsedTime(_lastMove) < MoveEvery) return;
                FlushMove();
            }
            else
            {
                FlushMove(); // a click must land where the cursor really is
                _urgent.Enqueue(message);
            }
        }
        _signal.Release();
    }

    void FlushMove()
    {
        if (_dx == 0 && _dy == 0) return;
        _urgent.Enqueue(new MouseMove(_dx, _dy));
        (_dx, _dy) = (0, 0);
        _lastMove = Stopwatch.GetTimestamp();
    }

    /// <summary>Send clipboard content, replacing any transfer still in progress.</summary>
    public void SendClip(ClipKind kind, byte[] data)
    {
        if (data.Length is 0 or > ClipAssembler.MaxBytes) return;
        lock (_clipLock) _clip = (kind, ++_clipId, data, 0);
        _signal.Release();
    }

    /// <summary>
    /// Send files. They are read on another task, so a slow disk does not hold up input.
    /// Copied files replace copied files still on their way. Dropped files are always sent, after whatever is going on.
    /// </summary>
    public void SendFiles(IEnumerable<Message> messages, Action<string> failed, bool dropped = false)
    {
        if (!dropped) CancelFiles();
        var transfer = new FileTransfer(dropped);
        lock (_clipLock)
        {
            if (_closed) return;
            _files.Add(transfer);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                foreach (var message in messages)
                {
                    await transfer.Queue.Writer.WriteAsync(message, transfer.Stop.Token);
                    _signal.Release();
                }
            }
            catch (OperationCanceledException)
            {
                if (dropped) failed("연결이 끊겨서 파일을 보내지 못했어요. 다시 끌어다 놓아 주세요.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lock (_clipLock)
                {
                    if (transfer.Stop.IsCancellationRequested) return; // replaced by a newer copy
                    Cancel(transfer);
                }
                failed($"파일을 보내지 못했어요({e.Message}).");
            }
        });
    }

    public bool IsSendingFiles { get { lock (_clipLock) return _files.Count > 0; } }

    /// <summary>Stop sending copied files, for example because something else was copied. Dropped files continue.</summary>
    public void CancelFiles()
    {
        lock (_clipLock)
            foreach (var transfer in _files.Where(f => !f.Dropped).ToArray()) Cancel(transfer);
    }

    void Cancel(FileTransfer transfer)
    {
        transfer.Stop.Cancel();
        _files.Remove(transfer);
        if (transfer.Started && !_closed) Send(new FilesCancel()); // otherwise the peer may be receiving another one
        _signal.Release(); // the next one may be waiting
    }

    Message? NextFileMessage()
    {
        lock (_clipLock)
        {
            if (_files.Count == 0 || !_files[0].Queue.Reader.TryRead(out var message)) return null;
            _files[0].Started = true;
            if (message is FilesEnd) _files.RemoveAt(0); // all sent: nothing left to cancel
            return message;
        }
    }

    /// <summary>Send a file at the lowest priority, and only while the laptop is not being controlled. Takes ownership of the stream.</summary>
    public void SendUpdate(UpdateBegin begin, Stream file)
    {
        lock (_clipLock)
        {
            if (_closed || _update is not null)
            {
                file.Dispose();
                return;
            }
            Send(begin);
            _update = file;
        }
        _signal.Release();
    }

    UpdateChunk? NextUpdateChunk()
    {
        if (Volatile.Read(ref _awake) % 2 == 1) return null;
        lock (_clipLock)
        {
            if (_update is null) return null;
            var buffer = new byte[ChunkSize];
            int read = _update.Read(buffer);
            if (read > 0) return new UpdateChunk(read == buffer.Length ? buffer : buffer[..read]);
            CloseUpdate();
            return null;
        }
    }

    void CloseUpdate()
    {
        lock (_clipLock)
        {
            _update?.Dispose();
            _update = null;
        }
    }

    /// <summary>Close a connection that was never run.</summary>
    public ValueTask CloseAsync() => stream.DisposeAsync();

    /// <summary>Runs until the connection ends for any reason, then closes the stream.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task[] loops = [ReadLoop(cts.Token), WriteLoop(cts.Token), HeartbeatLoop(cts.Token)];
        await Task.WhenAny(loops);
        lock (_clipLock)
        {
            _closed = true;
            foreach (var transfer in _files.ToArray()) Cancel(transfer);
        }
        CloseUpdate();
        cts.Cancel();
        await stream.DisposeAsync();
        try { await Task.WhenAll(loops); }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException or InvalidOperationException) { }
    }

    async Task ReadLoop(CancellationToken ct)
    {
        while (true)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            var message = await ReadFrameAsync(stream, MaxFrame, timeout.Token);
            if (message is ClipChunk chunk)
            {
                if (_assembler.Add(chunk) is { } data) ClipReceived?.Invoke(chunk.Kind, data);
            }
            else if (message is not Heartbeat)
            {
                Received?.Invoke(message);
            }
        }
    }

    async Task WriteLoop(CancellationToken ct)
    {
        var batch = new MemoryStream();
        while (true)
        {
            batch.SetLength(0);
            while (batch.Length < ChunkSize && _urgent.TryDequeue(out var message)) AppendFrame(batch, message);
            if (batch.Length == 0 && NextChunk() is { } chunk) AppendFrame(batch, chunk);
            if (batch.Length == 0)
                while (batch.Length < ChunkSize && NextFileMessage() is { } file) AppendFrame(batch, file);
            if (batch.Length == 0 && NextUpdateChunk() is { } update) AppendFrame(batch, update);
            if (batch.Length == 0)
            {
                await _signal.WaitAsync(ct);
                continue;
            }
            await stream.WriteAsync(batch.GetBuffer().AsMemory(0, (int)batch.Length), ct);
            await stream.FlushAsync(ct);
        }
    }

    async Task HeartbeatLoop(CancellationToken ct)
    {
        while (true)
        {
            Send(new Heartbeat());
            await Task.Delay(HeartbeatEvery, ct);
        }
    }

    ClipChunk? NextChunk()
    {
        lock (_clipLock)
        {
            if (_clip is not { } c) return null;
            int size = Math.Min(ChunkSize, c.Data.Length - c.Offset);
            var chunk = new ClipChunk(c.Kind, c.Id, c.Data.Length, c.Offset, c.Data.AsSpan(c.Offset, size).ToArray());
            _clip = c.Offset + size < c.Data.Length ? c with { Offset = c.Offset + size } : null;
            return chunk;
        }
    }

    static void AppendFrame(MemoryStream target, Message message)
    {
        var body = message.Encode();
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        target.Write(header);
        target.Write(body);
    }

    public static async Task WriteFrameAsync(Stream stream, Message message, CancellationToken ct)
    {
        var frame = new MemoryStream();
        AppendFrame(frame, message);
        await stream.WriteAsync(frame.ToArray(), ct);
        await stream.FlushAsync(ct);
    }

    public static async Task<Message> ReadFrameAsync(Stream stream, int maxLength, CancellationToken ct)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > maxLength) throw new InvalidDataException("Bad frame length");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, ct);
        return Message.Decode(body);
    }
}
