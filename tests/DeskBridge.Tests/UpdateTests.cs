using System.Security.Cryptography;
using DeskBridge.App;
using DeskBridge.Core;
using DeskBridge.Net;

namespace DeskBridge.Tests;

public sealed class UpdateTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("deskbridge-test").FullName;
    string Exe => Path.Combine(_dir, "DeskBridge.exe");
    string New => Path.Combine(_dir, "DeskBridge.new.exe");
    string Old => Path.Combine(_dir, "DeskBridge.old.exe");

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Handshake_stays_readable_for_older_versions()
    {
        // 0.4.0 and earlier sent exactly these bytes, and ignore anything after them.
        Assert.Equal(new Hello(false), Message.Decode([2, 0]));
        Assert.Equal(new Welcome(), Message.Decode([3]));
        Assert.Equal([2, 0], new Hello(false, "0.5.0").Encode()[..2]);
        Assert.Equal(3, new Welcome(true).Encode()[0]);
        Assert.Equal(new Hello(false, "0.5.0"), Message.Decode(new Hello(false, "0.5.0").Encode()));
        Assert.Equal(new Welcome(true), Message.Decode(new Welcome(true).Encode()));
        Assert.Equal(new Welcome(true), Message.Decode([3, 1])); // 0.5.0 to 0.6.1
        Assert.Equal(new Welcome(false, "0.7.0"), Message.Decode(new Welcome(false, "0.7.0").Encode()));
        Assert.Equal(new UpdateFailed("이유"), Message.Decode(new UpdateFailed("이유").Encode()));
    }

    [Theory]
    [InlineData("0.5.1", "0.5.0", null, true)]
    [InlineData("0.10.0", "0.9.0", null, true)]
    [InlineData("0.5.0", "0.5.0", null, false)]
    [InlineData("0.4.0", "0.5.0", null, false)]
    [InlineData("0.5.1", "0.5.0", "0.5.1", false)] // already failed once
    [InlineData("0.5.2", "0.5.0", "0.5.1", true)]
    [InlineData("", "0.5.0", null, false)]
    [InlineData("junk", "0.5.0", null, false)]
    public void Only_newer_versions_are_wanted(string offered, string own, string? failed, bool wanted) =>
        Assert.Equal(wanted, Updater.IsWanted(offered, own, failed));

    (UpdateReceiver Receiver, List<string> Log) Receiver()
    {
        var log = new List<string>();
        return (new UpdateReceiver(Exe, v => v == "9.0.0", (v, file) => log.Add($"ready {v} {Path.GetFileName(file)}"), (v, _) => log.Add($"failed {v}")), log);
    }

    [Fact]
    public void Complete_file_is_verified_and_reported()
    {
        var (r, log) = Receiver();
        byte[] data = RandomNumberGenerator.GetBytes(1000);
        r.Handle(new UpdateBegin("9.0.0", 1000, SHA256.HashData(data)));
        r.Handle(new UpdateChunk(data[..600]));
        Assert.Empty(log);
        r.Handle(new UpdateChunk(data[600..]));
        Assert.Equal(["ready 9.0.0 DeskBridge.new.exe"], log);
        Assert.True(data.AsSpan().SequenceEqual(File.ReadAllBytes(New)));
    }

    [Fact]
    public void Damaged_oversized_unwanted_or_interrupted_files_are_discarded()
    {
        var (r, log) = Receiver();
        byte[] data = [1, 2, 3, 4];
        r.Handle(new UpdateBegin("9.0.0", 4, SHA256.HashData([9])));
        r.Handle(new UpdateChunk(data));
        r.Handle(new UpdateBegin("9.0.0", 2, SHA256.HashData(data)));
        r.Handle(new UpdateChunk(data));
        Assert.Equal(["failed 9.0.0", "failed 9.0.0"], log);
        r.Handle(new UpdateBegin("1.0.0", 4, SHA256.HashData(data)));
        r.Handle(new UpdateChunk(data));
        r.Handle(new UpdateBegin("9.0.0", long.MaxValue, SHA256.HashData(data)));
        r.Handle(new UpdateBegin("9.0.0", 4, SHA256.HashData(data)));
        r.Handle(new UpdateChunk(data[..2]));
        r.Reset(); // connection lost: not a failure, just try again later
        Assert.Equal(3, log.Count);
        Assert.False(File.Exists(New));
    }

    [Fact]
    public void Swap_replaces_the_program_and_keeps_the_old_one_aside()
    {
        File.WriteAllText(Exe, "old");
        File.WriteAllText(New, "new");
        Assert.Null(Updater.Swap(Exe, New, _ => null));
        Assert.Equal("new", File.ReadAllText(Exe));
        Assert.Equal("old", File.ReadAllText(Old));
        Updater.CleanUp(Exe);
        Assert.Equal(Exe, Assert.Single(Directory.GetFiles(_dir)));
    }

    [Fact]
    public void Swap_keeps_the_current_program_when_the_new_one_does_not_run()
    {
        File.WriteAllText(Exe, "old");
        File.WriteAllText(New, "new");
        Assert.Equal("broken", Updater.Swap(Exe, New, _ => "broken"));
        Assert.Equal("old", File.ReadAllText(Exe));
        Assert.False(File.Exists(New));
    }

    [Fact]
    public void Swap_rolls_back_when_the_new_file_disappears()
    {
        File.WriteAllText(Exe, "old");
        File.WriteAllText(New, "new");
        Assert.NotNull(Updater.Swap(Exe, New, f => { File.Delete(f); return null; }));
        Assert.Equal("old", File.ReadAllText(Exe));
    }
}
