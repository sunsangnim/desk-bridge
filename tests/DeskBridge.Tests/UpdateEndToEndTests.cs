using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using DeskBridge.App;
using DeskBridge.Core;
using DeskBridge.Net;

namespace DeskBridge.Tests;

/// <summary>
/// Updates a real published exe over a real connection, on this machine only.
/// Runs from test-update.sh, which builds the two versions; does nothing otherwise.
/// </summary>
public class UpdateEndToEndTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Laptop_updates_itself_or_keeps_working(bool damaged)
    {
        if (Environment.GetEnvironmentVariable("DESKBRIDGE_OLD") is not { Length: > 0 } oldExe) return;
        string newExe = Environment.GetEnvironmentVariable("DESKBRIDGE_NEW")!;
        string newVersion = Version.Parse(FileVersionInfo.GetVersionInfo(newExe).FileVersion!).ToString(3);
        int port = damaged ? 47998 : 47997;

        string dir = Directory.CreateTempSubdirectory("deskbridge-e2e").FullName;
        string exe = Path.Combine(dir, "app", "DeskBridge.exe"), data = Path.Combine(dir, "data");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.Copy(oldExe, exe);
        using var pc = Identity.LoadOrCreate(Path.Combine(dir, "pc"));
        using var laptop = Identity.LoadOrCreate(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), JsonSerializer.Serialize(new Settings { Role = Role.Laptop, Port = port, PeerFingerprint = Identity.Fingerprint(pc) }));

        Process[] Running() => Process.GetProcessesByName("DeskBridge").Where(p => { try { return p.MainModule?.FileName == exe; } catch (Exception) { return false; } }).ToArray();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        async Task<Connection> Connect()
        {
            while (true)
            {
                try { return await ClientLink.ConnectAsync("127.0.0.1", port, Identity.Fingerprint(laptop), pc, cts.Token); }
                catch (IOException) { await Task.Delay(200, cts.Token); }
            }
        }

        try
        {
            using var first = Process.Start(new ProcessStartInfo(exe, ["--data", data]))!;
            var connection = await Connect();
            var ended = connection.RunAsync(cts.Token);

            // This test assembly has its own version, so ask as the newer PC would.
            Stream file = File.OpenRead(newExe);
            if (damaged)
            {
                // Arrives intact but is not a working program.
                byte[] junk = RandomNumberGenerator.GetBytes(1_000_000);
                file.Dispose();
                file = new MemoryStream(junk);
            }
            byte[] hash = SHA256.HashData(file);
            file.Position = 0;
            connection.SendUpdate(new UpdateBegin(newVersion, file.Length, hash), file);

            if (damaged)
            {
                await Task.Delay(4000, cts.Token);
                Assert.False(ended.IsCompleted);
                Assert.False(first.HasExited);
                Assert.Equal(exe, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(exe)!)));
                return;
            }

            await ended; // the old copy closes the connection when it hands over
            var again = await Connect();
            await again.CloseAsync();
            Assert.True(first.WaitForExit(5000));
            Assert.Equal(0, first.ExitCode);
            using var second = Assert.Single(Running());
            Assert.StartsWith(newVersion, FileVersionInfo.GetVersionInfo(exe).FileVersion);
            for (int i = 0; i < 20 && Directory.GetFiles(Path.GetDirectoryName(exe)!).Length > 1; i++) await Task.Delay(250);
            Assert.Equal(exe, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(exe)!)));
        }
        finally
        {
            foreach (var p in Running()) { p.Kill(); p.WaitForExit(); }
            Directory.Delete(dir, true);
        }
    }
}
