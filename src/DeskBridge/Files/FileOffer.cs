using DeskBridge.Core;

namespace DeskBridge.Files;

/// <summary>The message is ready to show to the user.</summary>
public sealed class FileOfferException(string message) : Exception(message);

/// <summary>Files and folders copied on this device, ready to be sent.</summary>
public sealed class FileOffer
{
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;
    public const int MaxEntries = 10_000, MaxPath = 1000;
    const int ChunkSize = 32 * 1024;
    static int _lastId;

    readonly record struct Item(string Source, string Path, bool IsDirectory, long Length);

    readonly List<Item> _items = [];
    readonly int _id = Interlocked.Increment(ref _lastId);

    public long TotalBytes { get; private set; }
    public int Count => _items.Count;

    FileOffer() { }

    /// <summary>Lists everything without reading contents. May take a moment for large folders.</summary>
    /// <exception cref="FileOfferException"/>
    public static FileOffer Scan(string[] paths)
    {
        var offer = new FileOffer();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string path in paths)
            {
                string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                if (name.Length == 0) throw new FileOfferException("드라이브 전체는 복사할 수 없어요.");
                string unique = name;
                for (int n = 2; !names.Add(unique); n++) unique = $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
                if (Directory.Exists(path)) offer.AddFolder(new DirectoryInfo(path), unique);
                else offer.AddFile(new FileInfo(path), unique);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FileOfferException($"파일을 읽을 수 없어요({e.Message}).");
        }
        return offer;
    }

    void AddFolder(DirectoryInfo folder, string path)
    {
        Add(new Item(folder.FullName, path, true, 0));
        foreach (var child in folder.EnumerateFileSystemInfos())
        {
            if (child.LinkTarget is not null) continue; // links can point anywhere, even back to this folder
            if (child is DirectoryInfo sub) AddFolder(sub, $"{path}/{child.Name}");
            else AddFile((FileInfo)child, $"{path}/{child.Name}");
        }
    }

    void AddFile(FileInfo file, string path) => Add(new Item(file.FullName, path, false, file.Length));

    void Add(Item item)
    {
        if (item.Path.Length > MaxPath) throw new FileOfferException("폴더가 너무 깊어서 복사할 수 없어요.");
        _items.Add(item);
        TotalBytes += item.Length;
        if (TotalBytes > MaxBytes) throw new FileOfferException("한 번에 2GB까지만 다른 기기로 복사할 수 있어요.");
        if (_items.Count > MaxEntries) throw new FileOfferException("한 번에 1만 개까지만 다른 기기로 복사할 수 있어요.");
    }

    /// <summary>Everything to send, read from disk as it is consumed.</summary>
    /// <exception cref="IOException">A file changed or cannot be read.</exception>
    public IEnumerable<Message> Messages(bool toDownloads = false)
    {
        yield return new FilesBegin(_id, _items.Count, TotalBytes, toDownloads);
        foreach (var item in _items)
        {
            if (item.IsDirectory)
            {
                yield return new FileEntry(_id, item.Path, true, 0, 0, false);
                continue;
            }
            using var file = new FileStream(item.Source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            yield return new FileEntry(_id, item.Path, false, item.Length, File.GetLastWriteTimeUtc(item.Source).Ticks, IsFromInternet(item.Source));
            for (long left = item.Length; left > 0;)
            {
                var buffer = new byte[Math.Min(ChunkSize, left)];
                int read = file.Read(buffer);
                if (read == 0) throw new IOException("보내는 동안 파일이 바뀌었어요");
                left -= read;
                yield return new FileData(_id, read == buffer.Length ? buffer : buffer[..read]);
            }
        }
        yield return new FilesEnd(_id);
    }

    // Windows keeps "downloaded from the internet" beside the file. Losing it would silence SmartScreen on the other device.
    public static bool IsFromInternet(string path)
    {
        const int SharingViolation = unchecked((int)0x80070020);
        try { return File.ReadAllText(path + ":Zone.Identifier") is var zone && (zone.Contains("ZoneId=3") || zone.Contains("ZoneId=4")); }
        catch (Exception e) when (e is UnauthorizedAccessException || e.HResult == SharingViolation) { return true; } // there is a mark, but it cannot be read
        catch (Exception e) when (e is IOException or NotSupportedException) { return false; } // no mark, or a disk without them
    }
}
