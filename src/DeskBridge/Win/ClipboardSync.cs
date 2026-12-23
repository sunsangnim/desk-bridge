using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using DeskBridge.Core;
using DeskBridge.Net;

namespace DeskBridge.Win;

/// <summary>Watches the clipboard and applies what the other device copied. Lives on the UI thread.</summary>
public sealed class ClipboardSync : NativeWindow, IDisposable
{
    const string Marker = "DeskBridge.Received"; // on everything we put there, so it is never sent back

    readonly Action<ClipKind, byte[]> _send;
    readonly Action<string> _notify;
    readonly Action<string[]?> _filesCopied;
    readonly System.Windows.Forms.Timer _settle = new() { Interval = 50 }; // programs often write in several steps

    /// <param name="filesCopied">Paths copied here, or null when something else took their place.</param>
    public ClipboardSync(Action<ClipKind, byte[]> send, Action<string[]?> filesCopied, Action<string> notify)
    {
        (_send, _filesCopied, _notify) = (send, filesCopied, notify);
        _settle.Tick += (_, _) => { _settle.Stop(); SendCurrent(); };
        CreateHandle(new CreateParams { Parent = -3 }); // message-only window
        Native.AddClipboardFormatListener(Handle);
    }

    public void Dispose()
    {
        _settle.Dispose();
        Native.RemoveClipboardFormatListener(Handle);
        DestroyHandle();
    }

    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        if (m.Msg == 0x031D) // WM_CLIPBOARDUPDATE
        {
            _settle.Stop();
            _settle.Start();
        }
        base.WndProc(ref m);
    }

    void SendCurrent()
    {
        try
        {
            if (Clipboard.GetDataObject() is not { } data) return;
            bool share = ShouldSend(data);
            var files = share ? ReadFiles(data) : null;
            _filesCopied(files);
            if (!share || files is not null || Read(data) is not { } content) return;
            if (content.Data.Length > ClipAssembler.MaxBytes)
                _notify("복사한 내용이 20MB를 넘어서 다른 기기로 보내지 않았어요.");
            else
                _send(content.Kind, content.Data);
        }
        catch (Exception e) when (e is ExternalException or OutOfMemoryException or ArgumentException) { } // busy or unreadable
    }

    public void Apply(ClipKind kind, byte[] data)
    {
        try { Clipboard.SetDataObject(CreateDataObject(kind, data), true, 10, 50); }
        catch (Exception e) when (e is ExternalException or OutOfMemoryException or ArgumentException) { }
    }

    /// <summary>Counts every change of the clipboard.</summary>
    public static uint ChangeCount => Native.GetClipboardSequenceNumber();

    public void ApplyFiles(string[] paths)
    {
        try { Clipboard.SetDataObject(CreateFilesObject(paths), true, 10, 50); }
        catch (ExternalException) { }
    }

    public static string[]? ReadFiles(IDataObject data) => data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files ? files : null;

    public static DataObject CreateFilesObject(string[] paths)
    {
        var result = new DataObject();
        result.SetData(DataFormats.FileDrop, paths);
        result.SetData("Preferred DropEffect", false, new MemoryStream(BitConverter.GetBytes(1))); // copy, so it can be pasted again
        result.SetData(Marker, false, new MemoryStream([1]));
        return result;
    }

    /// <summary>False for content we received and for anything marked as private, such as passwords.</summary>
    public static bool ShouldSend(IDataObject data)
    {
        if (data.GetDataPresent(Marker)) return false;
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || data.GetDataPresent("Clipboard Viewer Ignore")) return false;
        return !IsDenied(data, "CanIncludeInClipboardHistory") && !IsDenied(data, "CanUploadToCloudClipboard");
    }

    static bool IsDenied(IDataObject data, string format) =>
        data.GetData(format) is MemoryStream { Length: >= 4 } flag && BitConverter.ToInt32(flag.ToArray()) == 0;

    public static (ClipKind Kind, byte[] Data)? Read(IDataObject data)
    {
        if (data.GetData(DataFormats.UnicodeText) is string { Length: > 0 } text) return (ClipKind.Text, Encoding.UTF8.GetBytes(text));
        if (data.GetData("PNG") is MemoryStream { Length: > 0 } png) return (ClipKind.Image, png.ToArray());
        if (data.GetData(DataFormats.Bitmap) is Bitmap bitmap)
        {
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Png);
            return (ClipKind.Image, ms.ToArray());
        }
        return null;
    }

    public static DataObject CreateDataObject(ClipKind kind, byte[] data)
    {
        var result = new DataObject();
        if (kind == ClipKind.Text)
        {
            result.SetData(DataFormats.UnicodeText, Encoding.UTF8.GetString(data));
        }
        else
        {
            using var decoded = new Bitmap(new MemoryStream(data));
            result.SetData(DataFormats.Bitmap, true, new Bitmap(decoded)); // the copy does not depend on the stream
            result.SetData("PNG", false, new MemoryStream(data));
        }
        result.SetData(Marker, false, new MemoryStream([1]));
        return result;
    }
}
