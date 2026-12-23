using DeskBridge.Core;

namespace DeskBridge.Tests;

public class MessageTests
{
    public static TheoryData<Message> All => new()
    {
        new Heartbeat(), new Hello(true), new Welcome(), new Enter(3, Side.Right, 0.25f), new Leave(3, 0.75f),
        new MouseMove(-5, 1000), new MouseButton(5, true), new MouseWheel(-120, true),
        new KeyInput(0x15, 0x72, true, false), new ReleaseAll(),
    };

    [Theory, MemberData(nameof(All))]
    public void Round_trips(Message m) => Assert.Equal(m, Message.Decode(m.Encode()));

    [Fact]
    public void Round_trips_byte_payloads()
    {
        var c = Assert.IsType<ClipChunk>(Message.Decode(new ClipChunk(ClipKind.Image, 9, 100, 10, [1, 2, 3]).Encode()));
        Assert.Equal((ClipKind.Image, 9, 100, 10), (c.Kind, c.Id, c.Total, c.Offset));
        Assert.Equal([1, 2, 3], c.Data);
        var p = Assert.IsType<PairProof>(Message.Decode(new PairProof([4, 5], "노트북").Encode()));
        Assert.Equal([4, 5], p.Proof);
        Assert.Equal("노트북", p.Name);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 250 })]
    [InlineData(new byte[] { 4, 1, 2 })]
    public void Malformed_data_is_rejected(byte[] data) =>
        Assert.Throws<InvalidDataException>(() => Message.Decode(data));
}
