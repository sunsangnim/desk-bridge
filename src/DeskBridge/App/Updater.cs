using System.Diagnostics;
using System.Security.Cryptography;
using DeskBridge.Core;
using DeskBridge.Net;

namespace DeskBridge.App;

/// <summary>Keeps the laptop on the PC's version. The PC sends its own exe over the paired connection.</summary>
public static class Updater
{
    public const string SelfTestArg = "--self-test", AfterUpdateArg = "--after-update";
    public const long MaxBytes = 500L * 1024 * 1024;
    const long MinPublishedBytes = 50L * 1024 * 1024; // a development build is a small stub that cannot run elsewhere

    public static bool IsWanted(string offered, string own, string? failed) =>
        offered != failed && Version.TryParse(offered, out var theirs) && theirs > Version.Parse(own);

    static string NewPath(string exe) => Path.ChangeExtension(exe, ".new.exe");
    static string OldPath(string exe) => Path.ChangeExtension(exe, ".old.exe");
    internal static string DownloadPath(string exe) => NewPath(exe);

    /// <summary>PC side. Returns false when this copy cannot be sent.</summary>
    public static bool Offer(Connection connection, string exe)
    {
        try
        {
            var file = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length is < MinPublishedBytes or > MaxBytes)
            {
                file.Dispose();
                return false;
            }
            byte[] hash = SHA256.HashData(file);
            file.Position = 0;
            connection.SendUpdate(new UpdateBegin(AppVersion.Text, file.Length, hash), file);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Starts the new exe in a mode that only checks that it can run here.</summary>
    public static bool SelfTest(string file, string version, IEnumerable<string> args)
    {
        try
        {
            if (FileVersionInfo.GetVersionInfo(file).FileVersion is not { } found || !found.StartsWith(version + ".", StringComparison.Ordinal)) return false;
            using var process = Process.Start(new ProcessStartInfo(file, [SelfTestArg, .. args]) { UseShellExecute = false })!;
            if (process.WaitForExit(30_000)) return process.ExitCode == 0;
            process.Kill();
            return false;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { return false; }
    }

    /// <summary>Windows cannot overwrite a running exe but can rename it. Puts everything back if any step fails.</summary>
    public static bool Swap(string exe, string newFile, Func<string, bool> selfTest)
    {
        string old = OldPath(exe);
        bool moved = false;
        try
        {
            if (selfTest(newFile))
            {
                Retry(() => File.Move(exe, old, overwrite: true));
                moved = true;
                Retry(() => File.Move(newFile, exe));
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (moved) Retry(() => File.Move(old, exe));
        }
        TryDelete(newFile);
        return false;
    }

    /// <summary>Remove what an earlier update left behind.</summary>
    public static void CleanUp(string exe)
    {
        TryDelete(OldPath(exe));
        TryDelete(NewPath(exe));
    }

    // Virus scanners often hold a new file for a moment.
    static void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (attempt < 10 && e is not FileNotFoundException && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
    }

    internal static void TryDelete(string file)
    {
        try { if (File.Exists(file)) Retry(() => File.Delete(file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Laptop side: writes the offered exe next to the current one and checks it.</summary>
public sealed class UpdateReceiver(string exe, Func<string, bool> isWanted, Action<string, string> ready, Action<string> failed)
{
    readonly string _path = Updater.DownloadPath(exe);
    UpdateBegin? _begin;
    FileStream? _file;
    IncrementalHash? _hash;

    /// <summary>Called for every message; ignores the ones that are not about updates.</summary>
    public void Handle(Message message)
    {
        try
        {
            if (message is UpdateBegin begin) Begin(begin);
            else if (message is UpdateChunk chunk && _file is not null) Add(chunk.Data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Fail(); } // disk full or a read-only folder
    }

    /// <summary>Drop a partial download, for example when the connection ends.</summary>
    public void Reset()
    {
        if (_file is null) return;
        Close();
        Updater.TryDelete(_path);
    }

    void Begin(UpdateBegin begin)
    {
        Reset();
        if (!isWanted(begin.Version)) return;
        _begin = begin;
        if (begin.Length is <= 0 or > Updater.MaxBytes)
        {
            Fail();
            return;
        }
        _file = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.None);
        _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    }

    void Add(byte[] data)
    {
        if (data.Length > _begin!.Length - _file!.Length)
        {
            Fail();
            return;
        }
        _file.Write(data);
        _hash!.AppendData(data);
        if (_file.Length < _begin.Length) return;

        bool intact = CryptographicOperations.FixedTimeEquals(_hash.GetHashAndReset(), _begin.Sha256);
        if (!intact)
        {
            Fail();
            return;
        }
        Close();
        ready(_begin.Version, _path);
    }

    void Fail()
    {
        Reset();
        failed(_begin!.Version);
    }

    void Close()
    {
        _file?.Dispose();
        _hash?.Dispose();
        (_file, _hash) = (null, null);
    }
}
