using DeskBridge.Core;
using DeskBridge.Net;

namespace DeskBridge.Tests;

/// <summary>Runs alone: on a small CI machine, other tests delay the timers these depend on.</summary>
[CollectionDefinition(nameof(LatencyTests), DisableParallelization = true)]
public class RunsAlone;

[Collection(nameof(LatencyTests))]
public class LatencyTests
{
    /// <summary>Records what is written, and never has anything to read.</summary>
    sealed class Recorder : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken ct = default)
        {
            Write(b.Span);
            return default;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    static async Task<List<Message>> Record(Func<Connection, Task> use)
    {
        using var cts = new CancellationTokenSource();
        var stream = new Recorder();
        var connection = new Connection(stream);
        var run = connection.RunAsync(cts.Token);
        await use(connection);
        await Task.Delay(50);
        cts.Cancel();
        await run;
        var frames = new MemoryStream(stream.ToArray());
        var result = new List<Message>();
        while (frames.Position < frames.Length) result.Add(await Connection.ReadFrameAsync(frames, Connection.MaxFrame, default));
        return result;
    }

    [Fact]
    public async Task Fast_mouse_events_are_merged_without_losing_distance_or_order()
    {
        var sent = await Record(c =>
        {
            for (int i = 0; i < 1000; i++) c.Send(new MouseMove(1, -2));
            c.Send(new MouseButton(1, true));
            return Task.CompletedTask;
        });
        var moves = sent.OfType<MouseMove>().ToList();
        Assert.InRange(moves.Count, 1, 100);
        Assert.Equal((1000, -2000), (moves.Sum(m => m.Dx), moves.Sum(m => m.Dy)));
        Assert.True(sent.FindLastIndex(m => m is MouseMove) < sent.FindIndex(m => m is MouseButton));
    }

    [Fact]
    public async Task The_last_bit_of_movement_is_sent_without_waiting_for_more()
    {
        var sent = await Record(async c =>
        {
            c.KeepAwake = true;
            c.Send(new MouseMove(1, 0));
            c.Send(new MouseMove(1, 0));
            await Task.Delay(100);
        });
        Assert.Equal(2, sent.OfType<MouseMove>().Sum(m => m.Dx));
    }

    [Fact]
    public async Task Keeps_the_radio_awake_only_while_asked()
    {
        var awake = await Record(async c => { c.KeepAwake = true; await Task.Delay(600); c.KeepAwake = false; });
        var idle = await Record(async c => { c.KeepAwake = true; c.KeepAwake = false; await Task.Delay(600); });
        Assert.InRange(awake.Count, 20, 80);
        Assert.InRange(idle.Count, 1, 4);
    }

    [Fact]
    public async Task Update_waits_while_the_laptop_is_being_controlled()
    {
        int whileControlling = -1;
        var file = new MemoryStream(new byte[100_000]);
        var sent = await Record(async c =>
        {
            c.KeepAwake = true;
            c.SendUpdate(new UpdateBegin("9.0.0", file.Length, new byte[32]), file);
            await Task.Delay(200);
            whileControlling = (int)file.Position;
            c.KeepAwake = false;
            await Task.Delay(200);
        });
        Assert.Equal(0, whileControlling);
        Assert.Equal(100_000, sent.OfType<UpdateChunk>().Sum(u => u.Data.Length));
        Assert.True(sent.FindIndex(m => m is UpdateBegin) < sent.FindIndex(m => m is UpdateChunk));
    }
}
