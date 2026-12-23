namespace DeskBridge.Core;

public enum ClipKind : byte { Text = 1, Image = 2 }

public abstract record Message
{
    public byte[] Encode()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        switch (this)
        {
            case Heartbeat: w.Write((byte)1); break;
            case Hello m: w.Write((byte)2); w.Write(m.Pairing); w.Write(m.Version); break;
            case Welcome m: w.Write((byte)3); w.Write(m.WantsUpdate); w.Write(m.Version); break;
            case Enter m: w.Write((byte)4); w.Write(m.Session); w.Write((byte)m.Side); w.Write(m.Ratio); break;
            case Leave m: w.Write((byte)5); w.Write(m.Session); w.Write(m.Ratio); break;
            case MouseMove m: w.Write((byte)6); w.Write(m.Dx); w.Write(m.Dy); break;
            case MouseButton m: w.Write((byte)7); w.Write(m.Button); w.Write(m.Down); break;
            case MouseWheel m: w.Write((byte)8); w.Write(m.Delta); w.Write(m.Horizontal); break;
            case KeyInput m: w.Write((byte)9); w.Write(m.Vk); w.Write(m.Scan); w.Write(m.Extended); w.Write(m.Down); break;
            case ReleaseAll: w.Write((byte)10); break;
            case ClipChunk m:
                w.Write((byte)11); w.Write((byte)m.Kind); w.Write(m.Id); w.Write(m.Total); w.Write(m.Offset);
                w.Write(m.Data.Length); w.Write(m.Data);
                break;
            case PairProof m: w.Write((byte)12); w.Write(m.Proof.Length); w.Write(m.Proof); w.Write(m.Name); break;
            case UpdateBegin m: w.Write((byte)13); w.Write(m.Version); w.Write(m.Length); w.Write(m.Sha256.Length); w.Write(m.Sha256); break;
            case UpdateChunk m: w.Write((byte)14); w.Write(m.Data.Length); w.Write(m.Data); break;
            case UpdateFailed m: w.Write((byte)15); w.Write(m.Reason); break;
            case FilesBegin m: w.Write((byte)16); w.Write(m.Id); w.Write(m.Count); w.Write(m.TotalBytes); w.Write(m.ToDownloads); break;
            case FileEntry m:
                w.Write((byte)17); w.Write(m.Id); w.Write(m.Path); w.Write(m.IsDirectory); w.Write(m.Length);
                w.Write(m.ModifiedUtcTicks); w.Write(m.FromInternet);
                break;
            case FileData m: w.Write((byte)18); w.Write(m.Id); w.Write(m.Data.Length); w.Write(m.Data); break;
            case FilesEnd m: w.Write((byte)19); w.Write(m.Id); break;
            case FilesCancel: w.Write((byte)20); break;
            default: throw new InvalidOperationException(GetType().Name);
        }
        w.Flush();
        return ms.ToArray();
    }

    /// <exception cref="InvalidDataException">The data is not a complete, known message.</exception>
    public static Message Decode(ReadOnlySpan<byte> data)
    {
        using var r = new BinaryReader(new MemoryStream(data.ToArray()));
        try
        {
            return r.ReadByte() switch
            {
                1 => new Heartbeat(),
                2 => new Hello(r.ReadBoolean(), HasMore(r) ? r.ReadString() : ""),
                3 => new Welcome(HasMore(r) && r.ReadBoolean(), HasMore(r) ? r.ReadString() : ""),
                4 => new Enter(r.ReadInt32(), (Side)r.ReadByte(), r.ReadSingle()),
                5 => new Leave(r.ReadInt32(), r.ReadSingle()),
                6 => new MouseMove(r.ReadInt32(), r.ReadInt32()),
                7 => new MouseButton(r.ReadByte(), r.ReadBoolean()),
                8 => new MouseWheel(r.ReadInt32(), r.ReadBoolean()),
                9 => new KeyInput(r.ReadUInt16(), r.ReadUInt16(), r.ReadBoolean(), r.ReadBoolean()),
                10 => new ReleaseAll(),
                11 => new ClipChunk((ClipKind)r.ReadByte(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), ReadBytes(r)),
                12 => new PairProof(ReadBytes(r), r.ReadString()),
                13 => new UpdateBegin(r.ReadString(), r.ReadInt64(), ReadBytes(r)),
                14 => new UpdateChunk(ReadBytes(r)),
                15 => new UpdateFailed(r.ReadString()),
                16 => new FilesBegin(r.ReadInt32(), r.ReadInt32(), r.ReadInt64(), HasMore(r) && r.ReadBoolean()),
                17 => new FileEntry(r.ReadInt32(), r.ReadString(), r.ReadBoolean(), r.ReadInt64(), r.ReadInt64(), r.ReadBoolean()),
                18 => new FileData(r.ReadInt32(), ReadBytes(r)),
                19 => new FilesEnd(r.ReadInt32()),
                20 => new FilesCancel(),
                var type => throw new InvalidDataException($"Unknown message type {type}"),
            };
        }
        catch (Exception e) when (e is EndOfStreamException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("Malformed message", e);
        }
    }

    // Fields added after 0.4.0 are optional, and older versions ignore them. That keeps mixed versions connected.
    static bool HasMore(BinaryReader r) => r.BaseStream.Position < r.BaseStream.Length;

    static byte[] ReadBytes(BinaryReader r)
    {
        int length = r.ReadInt32();
        if (length < 0 || length > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException();
        return r.ReadBytes(length);
    }
}

public sealed record Heartbeat : Message;
public sealed record Hello(bool Pairing, string Version = "") : Message;
/// <param name="WantsUpdate">The laptop is older and can take the PC's version. Only then may update messages be sent.</param>
public sealed record Welcome(bool WantsUpdate = false, string Version = "") : Message;

// Copied files, sent in this order and only to a peer that supports them (0.7.0 and later).
/// <param name="ToDownloads">Dropped on the screen edge rather than copied. Understood by 0.9.0 and later.</param>
public sealed record FilesBegin(int Id, int Count, long TotalBytes, bool ToDownloads = false) : Message;
/// <param name="Path">Relative, separated by forward slashes. Never trusted by the receiver.</param>
public sealed record FileEntry(int Id, string Path, bool IsDirectory, long Length, long ModifiedUtcTicks, bool FromInternet) : Message;
public sealed record FileData(int Id, byte[] Data) : Message;
public sealed record FilesEnd(int Id) : Message;
public sealed record FilesCancel : Message;

public sealed record UpdateBegin(string Version, long Length, byte[] Sha256) : Message;
public sealed record UpdateChunk(byte[] Data) : Message;
/// <summary>Laptop to PC, only ever in answer to an update from that PC, so the PC is new enough to understand it.</summary>
public sealed record UpdateFailed(string Reason) : Message;
/// <summary>PC to laptop: input now goes to the laptop, starting from the given side.</summary>
public sealed record Enter(int Session, Side Side, float Ratio) : Message;
/// <summary>Laptop to PC: the cursor went back over the edge.</summary>
public sealed record Leave(int Session, float Ratio) : Message;
public sealed record MouseMove(int Dx, int Dy) : Message;
/// <param name="Button">1 left, 2 right, 3 middle, 4 and 5 side buttons.</param>
public sealed record MouseButton(byte Button, bool Down) : Message
{
    public const byte Left = 1;
}
public sealed record MouseWheel(int Delta, bool Horizontal) : Message;
public sealed record KeyInput(ushort Vk, ushort Scan, bool Extended, bool Down) : Message;
/// <summary>PC to laptop: the session ended, let go of everything.</summary>
public sealed record ReleaseAll : Message;
public sealed record ClipChunk(ClipKind Kind, int Id, int Total, int Offset, byte[] Data) : Message;
public sealed record PairProof(byte[] Proof, string Name) : Message;
