using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using DeskBridge.Core;
using DeskBridge.Files;
using DeskBridge.Net;

namespace DeskBridge.Tests;

public sealed class FileTransferTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("deskbridge-test").FullName;
    string Source => Path.Combine(_dir, "source");
    string Inbox => Path.Combine(_dir, "inbox");

    public FileTransferTests() => Directory.CreateDirectory(Source);
    public void Dispose() => Directory.Delete(_dir, true);

    string Write(string relative, byte[] data)
    {
        string path = Path.Combine(Source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    sealed class Inbound
    {
        public readonly TaskCompletionSource<string[]> Ready = new();
        public readonly TaskCompletionSource<string> Problem = new();
        public readonly FileReceiver Receiver;
        public readonly TaskCompletionSource<string[]> Dropped = new();
        public Inbound(string root) => Receiver = new FileReceiver(root, Path.Combine(root, "..", "downloads"), (_, _) => { },
            p => Ready.TrySetResult(p), p => Dropped.TrySetResult(p), p => Problem.TrySetResult(p));
    }

    static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Files_and_folders_arrive_intact_over_a_connection_while_input_keeps_flowing()
    {
        byte[] big = RandomNumberGenerator.GetBytes(30_000_000);
        string file = Write("사진 1.bin", big);
        Write("폴더/안쪽/메모.txt", "안녕"u8.ToArray());
        Write("폴더/빈 파일.txt", []);
        Directory.CreateDirectory(Path.Combine(Source, "폴더", "빈 폴더"));
        File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var server = await listener.AcceptTcpClientAsync();
        Connection from = new(client.GetStream()), to = new(server.GetStream());
        var inbound = new Inbound(Inbox);
        int moves = 0;
        to.Received += m => { if (m is MouseMove) moves++; else inbound.Receiver.Handle(m); };
        _ = from.RunAsync(cts.Token);
        _ = to.RunAsync(cts.Token);

        var offer = FileOffer.Scan([file, Path.Combine(Source, "폴더")]);
        Assert.Equal(30_000_006, offer.TotalBytes);
        from.SendFiles(offer.Messages(), p => inbound.Problem.TrySetResult(p));
        while (!inbound.Ready.Task.IsCompleted && !inbound.Problem.Task.IsCompleted) { from.Send(new MouseMove(1, 0)); await Task.Delay(5); }

        Assert.False(inbound.Problem.Task.IsCompleted, inbound.Problem.Task.IsCompleted ? await inbound.Problem.Task : "");
        var paths = await inbound.Ready.Task;
        Assert.Equal(["사진 1.bin", "폴더"], paths.Select(Path.GetFileName));
        Assert.True(big.AsSpan().SequenceEqual(File.ReadAllBytes(paths[0])));
        Assert.Equal(2020, File.GetLastWriteTimeUtc(paths[0]).Year);
        Assert.Equal("안녕", File.ReadAllText(Path.Combine(paths[1], "안쪽", "메모.txt")));
        Assert.Equal(0, new FileInfo(Path.Combine(paths[1], "빈 파일.txt")).Length);
        Assert.True(Directory.Exists(Path.Combine(paths[1], "빈 폴더")));
        Assert.True(moves > 0);
        cts.Cancel();
    }

    [Theory]
    [InlineData("a.txt", true)]
    [InlineData("폴더/b.txt", true)]
    [InlineData("..hidden", true)]
    [InlineData("../a.txt", false)]
    [InlineData("폴더/../../a.txt", false)]
    [InlineData("..\\a.txt", false)]
    [InlineData("C:/a.txt", false)]
    [InlineData("C:a.txt", false)]
    [InlineData("/a.txt", false)]
    [InlineData("//server/share/a.txt", false)]
    [InlineData("a.txt:stream", false)]
    [InlineData("폴더//a.txt", false)]
    [InlineData("NUL", false)]
    [InlineData("com1.txt", false)]
    [InlineData("a.txt.", false)]
    [InlineData("a ", false)]
    [InlineData("a\u0000b", false)]
    [InlineData("", false)]
    public void Only_plain_paths_inside_the_folder_are_accepted(string relative, bool ok) =>
        Assert.Equal(ok, FileReceiver.SafePath(Inbox, relative) is not null);

    [Fact]
    public async Task An_escaping_path_stops_the_transfer_and_writes_nothing_outside()
    {
        var i = new Inbound(Inbox);
        i.Receiver.Handle(new FilesBegin(1, 1, 3));
        i.Receiver.Handle(new FileEntry(1, "../../evil.txt", false, 3, 0, false));
        i.Receiver.Handle(new FileData(1, [1, 2, 3]));
        i.Receiver.Handle(new FilesEnd(1));
        await i.Problem.Task.WaitAsync(Soon);
        await Task.Delay(100);
        Assert.False(i.Ready.Task.IsCompleted);
        Assert.Empty(Directory.GetFiles(_dir, "evil.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task More_data_than_announced_or_a_missing_part_is_refused()
    {
        var tooMuch = new Inbound(Inbox);
        tooMuch.Receiver.Handle(new FilesBegin(1, 1, 3));
        tooMuch.Receiver.Handle(new FileEntry(1, "a", false, 3, 0, false));
        tooMuch.Receiver.Handle(new FileData(1, [1, 2, 3, 4]));
        await tooMuch.Problem.Task.WaitAsync(Soon);

        var short_ = new Inbound(Inbox);
        short_.Receiver.Handle(new FilesBegin(2, 1, 3));
        short_.Receiver.Handle(new FileEntry(2, "a", false, 3, 0, false));
        short_.Receiver.Handle(new FileData(2, [1]));
        short_.Receiver.Handle(new FilesEnd(2));
        await short_.Problem.Task.WaitAsync(Soon);

        var huge = new Inbound(Inbox);
        huge.Receiver.Handle(new FilesBegin(3, 1, FileOffer.MaxBytes + 1));
        await huge.Problem.Task.WaitAsync(Soon);
        Assert.Empty(Directory.Exists(Inbox) ? Directory.GetFiles(Inbox, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task A_size_that_overflows_the_total_is_refused()
    {
        var i = new Inbound(Inbox);
        i.Receiver.Handle(new FilesBegin(1, 2, 3));
        i.Receiver.Handle(new FileEntry(1, "a", false, 3, 0, false));
        i.Receiver.Handle(new FileData(1, [1, 2, 3]));
        i.Receiver.Handle(new FileEntry(1, "b", false, long.MaxValue, 0, false));
        await i.Problem.Task.WaitAsync(Soon);
    }

    [Fact]
    public async Task An_older_copy_that_fails_late_does_not_cancel_the_newer_one()
    {
        var connection = new Connection(Stream.Null);
        using var reading = new ManualResetEventSlim();
        using var fail = new ManualResetEventSlim();
        IEnumerable<Message> Failing()
        {
            yield return new FilesBegin(1, 1, 0);
            reading.Set();
            fail.Wait();
            throw new IOException("old");
        }
        bool reported = false;
        connection.SendFiles(Failing(), _ => reported = true);
        Assert.True(reading.Wait(Soon));
        connection.SendFiles([new FilesBegin(2, 1, 0)], _ => { });
        fail.Set();
        await Task.Delay(300);
        Assert.True(connection.IsSendingFiles);
        Assert.False(reported); // the user already moved on
    }

    [Fact]
    public async Task A_newer_copy_replaces_an_unfinished_one()
    {
        var i = new Inbound(Inbox);
        i.Receiver.Handle(new FilesBegin(1, 1, 10));
        i.Receiver.Handle(new FileEntry(1, "old", false, 10, 0, false));
        i.Receiver.Handle(new FilesBegin(2, 1, 1));
        i.Receiver.Handle(new FileData(1, [9]));
        i.Receiver.Handle(new FileEntry(2, "new", false, 1, 0, true));
        i.Receiver.Handle(new FileData(2, [7]));
        i.Receiver.Handle(new FilesEnd(2));
        var paths = await i.Ready.Task.WaitAsync(Soon);
        Assert.Equal(7, Assert.Single(File.ReadAllBytes(Assert.Single(paths))));
        Assert.Contains("ZoneId=3", File.ReadAllText(paths[0] + ":Zone.Identifier")); // still marked as downloaded
        Assert.Single(Directory.GetFiles(Inbox, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Losing_the_connection_reports_an_unfinished_transfer_only()
    {
        var i = new Inbound(Inbox);
        i.Receiver.Reset();
        i.Receiver.Handle(new FilesBegin(1, 1, 10));
        i.Receiver.Reset();
        Assert.Contains("연결", await i.Problem.Task.WaitAsync(Soon));
    }

    [Fact]
    public void Same_names_from_different_folders_are_kept_apart()
    {
        var offer = FileOffer.Scan([Write("x/a.txt", [1]), Write("y/a.txt", [2])]);
        Assert.Equal(["a.txt", "a (2).txt"], offer.Messages().OfType<FileEntry>().Select(e => e.Path));
    }

    [Fact]
    public void A_download_mark_is_kept_even_when_it_cannot_be_read()
    {
        string file = Write("a.exe", [1]);
        Assert.False(FileOffer.IsFromInternet(file));
        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        Assert.True(FileOffer.IsFromInternet(file));
        using var locked = new FileStream(file + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(FileOffer.IsFromInternet(file));
    }

    [Fact]
    public void Missing_files_are_explained()
    {
        Assert.Throws<FileOfferException>(() => FileOffer.Scan([Path.Combine(Source, "none.txt")]));
        Assert.Throws<FileOfferException>(() => FileOffer.Scan([Path.GetPathRoot(Source)!]));
    }

    [Fact]
    public void Old_received_folders_are_removed_but_recent_ones_stay()
    {
        foreach (var (name, age) in new[] { ("1", 3.0), ("2", 2.0), ("3", 0.1) })
        {
            string d = Directory.CreateDirectory(Path.Combine(Inbox, name)).FullName;
            Directory.SetCreationTimeUtc(d, DateTime.UtcNow.AddDays(-age));
        }
        FileReceiver.CleanUp(Inbox, TimeSpan.FromDays(1));
        Assert.Equal(["3"], Directory.GetDirectories(Inbox).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Dropped_files_go_to_downloads_without_overwriting()
    {
        string downloads = Directory.CreateDirectory(Path.Combine(_dir, "downloads")).FullName;
        File.WriteAllText(Path.Combine(downloads, "a.txt"), "mine");
        Directory.CreateDirectory(Path.Combine(downloads, "v1.2"));
        var i = new Inbound(Inbox);
        foreach (var m in FileOffer.Scan([Write("a.txt", [1]), Path.GetDirectoryName(Write("v1.2/b.txt", [2]))!]).Messages(toDownloads: true)) i.Receiver.Handle(m);
        var paths = await i.Dropped.Task.WaitAsync(Soon);
        Assert.Equal(["a (2).txt", "v1.2 (2)"], paths.Select(Path.GetFileName));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(downloads, "a.txt")));
        Assert.Equal(2, Assert.Single(File.ReadAllBytes(Path.Combine(downloads, "v1.2 (2)", "b.txt"))));
        Assert.False(i.Ready.Task.IsCompleted); // the clipboard is left alone
    }

    [Fact]
    public async Task Copying_something_else_does_not_stop_dropped_files()
    {
        byte[] big = RandomNumberGenerator.GetBytes(5_000_000);
        string file = Write("big.bin", big);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
        using var server = await listener.AcceptTcpClientAsync();
        Connection from = new(client.GetStream()), to = new(server.GetStream());
        var i = new Inbound(Inbox);
        to.Received += i.Receiver.Handle;
        void Fail(string p) => i.Problem.TrySetResult(p);
        from.SendFiles(FileOffer.Scan([file]).Messages(toDownloads: true), Fail, dropped: true);
        from.SendFiles(FileOffer.Scan([file]).Messages(), Fail); // waits its turn
        await Task.Delay(100); // both are read ahead as far as they go
        from.CancelFiles();
        from.SendFiles(FileOffer.Scan([Write("copied.txt", [1])]).Messages(), Fail);
        _ = from.RunAsync(cts.Token);
        _ = to.RunAsync(cts.Token);
        var dropped = await i.Dropped.Task.WaitAsync(Soon);
        Assert.True(big.AsSpan().SequenceEqual(File.ReadAllBytes(dropped[0])));
        Assert.Equal("copied.txt", Path.GetFileName(Assert.Single(await i.Ready.Task.WaitAsync(Soon))));
        Assert.False(i.Problem.Task.IsCompleted);
        cts.Cancel();
    }

    [Theory]
    [InlineData("setup.EXE", true)]
    [InlineData("run.ps1", true)]
    [InlineData("link.lnk", true)]
    [InlineData("a.zip", true)]
    [InlineData("a.docm", true)]
    [InlineData("a.xll", true)]
    [InlineData("a.msixbundle", true)]
    [InlineData("a.unknown", true)]
    [InlineData("no extension", true)]
    [InlineData("사진.jpg", false)]
    [InlineData("보고서.docx", false)]
    public async Task Only_plain_documents_and_media_are_trusted_to_be_unmarked(string name, bool marked)
    {
        var i = new Inbound(Inbox);
        i.Receiver.Handle(new FilesBegin(1, 1, 1, ToDownloads: true));
        i.Receiver.Handle(new FileEntry(1, name, false, 1, 0, FromInternet: false));
        i.Receiver.Handle(new FileData(1, [1]));
        i.Receiver.Handle(new FilesEnd(1));
        Assert.Equal(marked, FileOffer.IsFromInternet(Assert.Single(await i.Dropped.Task.WaitAsync(Soon))));
    }

    [Fact]
    public void Older_versions_only_copy()
    {
        Assert.Equal(new FilesBegin(1, 2, 3, true), Message.Decode(new FilesBegin(1, 2, 3, true).Encode()));
        Assert.Equal(new FilesBegin(1, 2, 3), Message.Decode(new FilesBegin(1, 2, 3).Encode()[..^1])); // 0.7.0 to 0.8.2
        Assert.False(new Connection(Stream.Null) { PeerVersion = "0.8.2" }.PeerTakesDrops);
        Assert.True(new Connection(Stream.Null) { PeerVersion = "0.9.0" }.PeerTakesDrops);
    }
}
