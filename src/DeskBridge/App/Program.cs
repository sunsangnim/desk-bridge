using System.Security.Cryptography;
using System.Text;

namespace DeskBridge.App;

static class Program
{
    /// <param name="args">--data DIR keeps settings somewhere else, for testing.</param>
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string data = args is ["--data", var dir]
            ? Path.GetFullPath(dir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskBridge");

        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())), 0, 8);
        using var single = new Mutex(true, $"DeskBridge-{id}", out bool first);
        if (!first)
        {
            MessageBox.Show("Desk Bridge가 이미 실행 중이에요. 작업 표시줄 오른쪽 아래의 아이콘을 확인해 주세요.", "Desk Bridge");
            return;
        }

        var settings = Settings.Load(data);
        if (settings.Role is null)
        {
            using var form = new RoleForm();
            if (form.ShowDialog() != DialogResult.OK) return;
            settings.Role = form.Chosen;
            settings.Save();
        }

        using var identity = Net.Identity.LoadOrCreate(data);
        Application.Run(settings.Role == Role.Pc ? new PcApp(settings, identity) : new LaptopApp(settings, identity));
    }
}
