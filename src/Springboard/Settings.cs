using System.Text.Json;

namespace Springboard;

static class Log
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Springboard");
    static readonly object gate = new();

    public static void Write(string line)
    {
        try { lock (gate) { Directory.CreateDirectory(Dir); File.AppendAllText(Path.Combine(Dir, "springboard.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}"); } }
        catch { } // logging must never take the app down
    }
}

sealed class Settings
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Springboard");
    static string FilePath => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Win key and the Start button open Springboard instead of Windows' Start.</summary>
    public bool ReplaceStart { get; set; } = true;
    public string Theme { get; set; } = "Dark";
    /// <summary>Pinned apps, by <see cref="AppEntry.Target"/>.</summary>
    public List<string> Pinned { get; set; } = [];

    public static Settings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) { Log.Write("Settings unreadable, using defaults: " + e.Message); }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true); // a crash mid-write never leaves a half file
    }
}

/// <summary>Colours are #AARRGGBB or #RRGGBB.</summary>
sealed class Theme
{
    public string Name { get; set; } = "";
    /// <summary>Menu background; its alpha is the transparency.</summary>
    public string Background { get; set; } = "#F01F1F1F";
    /// <summary>The program list on the left.</summary>
    public string Panel { get; set; } = "#FF2B2B2B";
    public string Foreground { get; set; } = "#FFFFFFFF";
    public string Accent { get; set; } = "#FF3A96DD";
    public string Hover { get; set; } = "#40FFFFFF";
    /// <summary>Blur what's behind the menu (looks best with a see-through background and square corners).</summary>
    public bool Blur { get; set; }
    public double CornerRadius { get; set; } = 8;
    public bool BuiltIn => BuiltIns.Any(b => b.Name == Name);

    public static readonly string Dir = Path.Combine(Settings.Dir, "Themes");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static readonly Theme[] BuiltIns =
    [
        new() { Name = "Dark" },
        new() { Name = "Light", Background = "#F8F3F3F3", Panel = "#FFFFFFFF", Foreground = "#FF1B1B1B", Accent = "#FF005FB8", Hover = "#20000000" },
        new() { Name = "Glass", Background = "#902B4A6F", Panel = "#E6FFFFFF", Foreground = "#FFFFFFFF", Accent = "#FF4CC2FF", Hover = "#40FFFFFF", Blur = true, CornerRadius = 0 },
        new() { Name = "Midnight", Background = "#F0101A2C", Panel = "#FF16233A", Foreground = "#FFE6EDF7", Accent = "#FF7AA2F7", Hover = "#307AA2F7" },
    ];

    public static List<Theme> All()
    {
        var list = BuiltIns.ToList();
        if (Directory.Exists(Dir))
            foreach (var f in Directory.GetFiles(Dir, "*.json"))
            {
                try
                {
                    var t = JsonSerializer.Deserialize<Theme>(File.ReadAllText(f));
                    if (t != null && !string.IsNullOrWhiteSpace(t.Name) && !t.BuiltIn) list.Add(t);
                }
                catch (Exception e) { Log.Write($"Theme {Path.GetFileName(f)} skipped: {e.Message}"); }
            }
        return list;
    }

    public static Theme Find(string name) => All().FirstOrDefault(t => t.Name == name) ?? BuiltIns[0];

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        string safe = string.Concat(Name.Split(Path.GetInvalidFileNameChars()));
        File.WriteAllText(Path.Combine(Dir, safe + ".json"), JsonSerializer.Serialize(this, Json));
    }

    public Theme Copy(string name) => new() { Name = name, Background = Background, Panel = Panel, Foreground = Foreground, Accent = Accent, Hover = Hover, Blur = Blur, CornerRadius = CornerRadius };

    /// <summary>A WPF brush from a colour string; null if it isn't one.</summary>
    public static System.Windows.Media.SolidColorBrush? Brush(string colour)
    {
        try
        {
            var b = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(colour));
            b.Freeze();
            return b;
        }
        catch { return null; }
    }
}
