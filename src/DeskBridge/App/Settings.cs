using System.Text.Json;
using System.Text.Json.Serialization;
using DeskBridge.Core;

namespace DeskBridge.App;

[JsonConverter(typeof(JsonStringEnumConverter<Role>))]
public enum Role { Pc, Laptop }

public sealed class Settings
{
    string _path = "";

    public Role? Role { get; set; }
    public int Port { get; set; } = 47811;
    public string? PeerFingerprint { get; set; }
    public string? PeerName { get; set; }
    /// <summary>What the user typed when pairing. The peer's name is the fallback when the address changes.</summary>
    public string? PeerAddress { get; set; }
    /// <summary>The laptop's top left corner in the PC's desktop coordinates. Null until placed.</summary>
    public int? LaptopX { get; set; }
    public int? LaptopY { get; set; }
    /// <summary>With Side, the placement saved by versions before 0.3. Only used to work out the first position.</summary>
    public string? EdgeScreen { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter<Side>))]
    public Side Side { get; set; } = Side.Left;
    /// <summary>Percent.</summary>
    public int PointerSpeed { get; set; } = 100;
    public bool BlockInFullscreen { get; set; } = true;
    /// <summary>Lets the mouse cross while a browser is in full screen, for watching a video beside the laptop.</summary>
    public bool AllowBrowserFullscreen { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>The release the user chose not to be asked about again.</summary>
    public string? SkippedVersion { get; set; }
    /// <summary>Why the laptop last refused an update. Kept because a notification is easy to miss.</summary>
    public string? LastUpdateProblem { get; set; }
    /// <summary>The exe the firewall rule was made for.</summary>
    public string? FirewallExe { get; set; }

    public static Settings Load(string directory)
    {
        string path = Path.Combine(directory, "settings.json");
        Settings settings = new();
        try
        {
            if (File.Exists(path)) settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? settings;
        }
        catch (JsonException) { } // damaged file: start over
        settings.PointerSpeed = Math.Clamp(settings.PointerSpeed, 50, 200);
        settings._path = path;
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _path, overwrite: true);
    }
}
