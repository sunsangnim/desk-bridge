using System.Security.Cryptography;
using System.Text;

namespace DeskBridge.App;

static class Program
{
    /// <summary>Running with --data DIR: settings live there, and the laptop role only listens on this machine.</summary>
    public static bool Testing => DataArgs.Length > 0;
    public static string[] DataArgs { get; private set; } = [];
    public static bool AfterUpdate { get; private set; }
    /// <summary>Files from the other device wait here until they are pasted.</summary>
    public static string ReceivedFolder => Testing
        ? Path.Combine(DataArgs[1], "Received")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskBridge", "Received");

    /// <summary>Where files dropped on the other device's edge arrive. The user may have moved the folder.</summary>
    public static string DownloadsFolder => Testing
        ? Path.Combine(DataArgs[1], "Downloads")
        : Win.Native.SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, 0);

    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        int at = Array.IndexOf(args, "--data");
        if (at >= 0 && at + 1 < args.Length) DataArgs = ["--data", Path.GetFullPath(args[at + 1])];
        AfterUpdate = args.Contains(Updater.AfterUpdateArg);
        string data = Testing ? DataArgs[1] : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskBridge");

        if (args.Contains(Updater.SelfTestArg)) return SelfTest(data);

        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())), 0, 8);
        using var single = new Mutex(false, $"DeskBridge-{id}");
        if (!Acquire(single, AfterUpdate ? TimeSpan.FromSeconds(20) : TimeSpan.Zero))
        {
            MessageBox.Show("Desk Bridge가 이미 실행 중이에요. 작업 표시줄 오른쪽 아래의 아이콘을 확인해 주세요.", "Desk Bridge");
            return 1;
        }

        var settings = Settings.Load(data);
        Theme.Mode = settings.Theme;
        if (settings.Role is null)
        {
            using var form = new RoleForm();
            if (form.ShowDialog() != DialogResult.OK) return 0;
            settings.Role = form.Chosen;
            settings.Save();
        }

        using var identity = Net.Identity.LoadOrCreate(data);
        Application.Run(settings.Role == Role.Pc ? new PcApp(settings, identity) : new LaptopApp(settings, identity));
        single.ReleaseMutex();
        return 0;
    }

    static bool Acquire(Mutex mutex, TimeSpan wait)
    {
        try { return mutex.WaitOne(wait); }
        catch (AbandonedMutexException) { return true; } // the last copy was killed; it is ours now
    }

    /// <summary>Run by the old version before it hands over: can this one start here and read the settings?</summary>
    static int SelfTest(string data)
    {
        try
        {
            Settings.Load(data);
            using var identity = Net.Identity.LoadOrCreate(data);
            using var form = new LaptopForm(false, _ => { }, () => { }, default, _ => { });
            _ = form.Handle;
            return identity.HasPrivateKey ? 0 : 1;
        }
        catch (Exception) { return 1; }
    }
}
