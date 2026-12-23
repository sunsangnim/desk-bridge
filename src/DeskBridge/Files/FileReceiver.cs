using System.Threading.Channels;
using DeskBridge.Core;

namespace DeskBridge.Files;

/// <summary>
/// Writes files from the other device into a folder of our own. Works on its own task,
/// because a slow disk or virus scanner must not hold up mouse input on the connection.
/// </summary>
public sealed class FileReceiver
{
    static readonly char[] BadCharacters = Path.GetInvalidFileNameChars(); // includes slashes, colon and control characters

    // Only these can arrive without the "downloaded from the internet" mark, when the sender says they have none.
    // Everything else is marked, so Windows warns before running it: the laptop cannot otherwise control the PC,
    // and must not be able to slip a trusted-looking program onto it.
    static readonly HashSet<string> Plain = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".json", ".log", ".srt", ".smi",
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".tif", ".tiff",
        ".mp3", ".m4a", ".wav", ".flac", ".ogg", ".mp4", ".mkv", ".mov", ".avi", ".webm",
        ".pdf", ".docx", ".xlsx", ".pptx", ".hwp", ".hwpx", // no macro formats
    };

    readonly string _root, _downloads;
    readonly Action<int, long> _started;
    readonly Action<string[]> _ready, _dropped;
    readonly Action<string> _problem;
    readonly Channel<Message?> _queue = Channel.CreateBounded<Message?>(new BoundedChannelOptions(512) { SingleReader = true }); // up to 16 MB

    // Used only by the writing task.
    FilesBegin? _batch;
    string _folder = "";
    readonly List<string> _top = [];
    int _entries;
    long _announced, _left;
    FileStream? _file;
    FileEntry? _entry;

    /// <param name="started">Number of files and folders, and total bytes.</param>
    /// <param name="ready">The received files and folders, complete.</param>
    /// <param name="dropped">Files and folders that were dropped on the edge, already in the downloads folder.</param>
    /// <param name="problem">Ready to show to the user.</param>
    public FileReceiver(string root, string downloads, Action<int, long> started, Action<string[]> ready, Action<string[]> dropped, Action<string> problem)
    {
        (_root, _downloads, _started, _ready, _dropped, _problem) = (root, downloads, started, ready, dropped, problem);
        _ = Task.Run(RunAsync);
    }

    /// <summary>Called for every message; ignores the ones that are not about files.</summary>
    public void Handle(Message message)
    {
        if (message is FilesBegin or FileEntry or FileData or FilesEnd or FilesCancel) Enqueue(message);
    }

    /// <summary>The connection ended.</summary>
    public void Reset() => Enqueue(null);

    void Enqueue(Message? message)
    {
        if (!_queue.Writer.TryWrite(message)) _queue.Writer.WriteAsync(message).AsTask().GetAwaiter().GetResult();
    }

    async Task RunAsync()
    {
        await foreach (var message in _queue.Reader.ReadAllAsync())
        {
            try { Process(message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                Discard();
                _problem($"파일을 받지 못했어요({e.Message}).");
            }
        }
    }

    void Process(Message? message)
    {
        switch (message)
        {
            case null when _batch is not null:
                Discard();
                _problem("연결이 끊겨서 파일을 받지 못했어요. 다시 복사해 주세요.");
                break;
            case FilesBegin m:
                Discard();
                Begin(m);
                break;
            case FileEntry m when m.Id == _batch?.Id: Entry(m); break;
            case FileData m when m.Id == _batch?.Id: Data(m.Data); break;
            case FilesEnd m when m.Id == _batch?.Id: End(); break;
            case FilesCancel: Discard(); break;
        }
    }

    void Begin(FilesBegin m)
    {
        if (m.TotalBytes is < 0 or > FileOffer.MaxBytes || m.Count is <= 0 or > FileOffer.MaxEntries) throw new InvalidDataException("크기가 이상해요");
        Directory.CreateDirectory(_root);
        CleanUp(_root, TimeSpan.FromHours(1)); // earlier ones may still be being pasted
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_root))!).AvailableFreeSpace < m.TotalBytes + 500_000_000) throw new IOException("디스크 공간이 부족해요");
        _folder = Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"))).FullName;
        (_batch, _entries, _announced) = (m, 0, 0);
        _top.Clear();
        _started(m.Count, m.TotalBytes);
    }

    void Entry(FileEntry m)
    {
        FinishFile();
        if (++_entries > _batch!.Count || m.Length < 0 || m.Length > _batch.TotalBytes - _announced) throw new InvalidDataException("크기가 맞지 않아요");
        _announced += m.Length;
        string path = SafePath(_folder, m.Path) ?? throw new InvalidDataException("허용되지 않는 파일 이름이에요");
        string top = Path.Combine(_folder, m.Path.Split('/')[0]);
        if (!_top.Contains(top)) _top.Add(top);
        if (m.IsDirectory)
        {
            Directory.CreateDirectory(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        (_entry, _left) = (m, m.Length);
    }

    void Data(byte[] data)
    {
        if (_file is null || data.Length > _left) throw new InvalidDataException("크기가 맞지 않아요");
        _file.Write(data);
        _left -= data.Length;
    }

    void FinishFile()
    {
        if (_file is null) return;
        if (_left != 0) throw new InvalidDataException("파일이 덜 왔어요");
        string path = _file.Name;
        _file.Dispose();
        _file = null;
        if (_entry!.FromInternet || !Plain.Contains(Path.GetExtension(path))) File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        if (_entry.ModifiedUtcTicks > DateTime.UnixEpoch.Ticks && _entry.ModifiedUtcTicks < DateTime.MaxValue.Ticks)
            File.SetLastWriteTimeUtc(path, new DateTime(_entry.ModifiedUtcTicks, DateTimeKind.Utc));
    }

    void End()
    {
        FinishFile();
        if (_entries != _batch!.Count) throw new InvalidDataException("파일이 덜 왔어요");
        bool toDownloads = _batch.ToDownloads;
        _batch = null;
        if (!toDownloads)
        {
            _ready([.. _top]);
            return;
        }
        Directory.CreateDirectory(_downloads);
        _dropped([.. _top.Select(MoveToDownloads)]);
        Delete(_folder);
    }

    /// <summary>Never overwrites: a taken name gets a number.</summary>
    string MoveToDownloads(string source)
    {
        string name = Path.GetFileName(source), target = Path.Combine(_downloads, name);
        bool isFolder = Directory.Exists(source);
        string stem = isFolder ? name : Path.GetFileNameWithoutExtension(name), extension = isFolder ? "" : Path.GetExtension(name);
        for (int n = 2; Path.Exists(target); n++) target = Path.Combine(_downloads, $"{stem} ({n}){extension}");
        if (isFolder) Microsoft.VisualBasic.FileIO.FileSystem.MoveDirectory(source, target); // unlike Directory.Move, also works to another drive
        else File.Move(source, target);
        return target;
    }

    void Discard()
    {
        _file?.Dispose();
        _file = null;
        if (_batch is null) return;
        _batch = null;
        Delete(_folder);
    }

    /// <summary>The full path for a sender's relative path, or null for anything that is not a plain path inside the folder.</summary>
    public static string? SafePath(string folder, string relative)
    {
        if (relative.Length is 0 or > FileOffer.MaxPath) return null;
        foreach (string part in relative.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.IndexOfAny(BadCharacters) >= 0 || part[^1] is '.' or ' ') return null;
            string device = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return null;
            if (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && (char.IsDigit(device[3]) || device[3] is '¹' or '²' or '³')) return null;
        }
        string root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar, full = Path.GetFullPath(Path.Combine(folder, relative));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    /// <summary>Delete received folders older than the given age.</summary>
    public static void CleanUp(string root, TimeSpan age)
    {
        if (!Directory.Exists(root)) return;
        foreach (string folder in Directory.GetDirectories(root))
            if (DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > age) Delete(folder);
    }

    static void Delete(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // in use; a later clean-up gets it
    }
}
