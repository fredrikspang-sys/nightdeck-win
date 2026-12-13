using System.Globalization;
using System.IO;
using Nightdeck.Core;

namespace Nightdeck;

public static class SettingsStore
{
    /// <summary>NIGHTDECK_CONFIG overrides the path. For testing. Read on each call so tests can point at a temp file.</summary>
    public static string FilePath => ConfigPath();

    static string ConfigPath()
    {
        string env = Environment.GetEnvironmentVariable("NIGHTDECK_CONFIG") ?? "";
        if (env.Trim().Length > 0) return env.Trim();
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nightdeck", "config");
    }

    public static AppSettings Load()
    {
        var s = new AppSettings();
        if (!File.Exists(FilePath)) return s;
        foreach (var raw in File.ReadAllLines(FilePath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim().Trim('"');
            switch (key)
            {
                case "host": s.Host = value; break;
                case "port": if (int.TryParse(value, out int p)) s.Port = p; break;
                case "discovery": s.Discovery = IsOn(value); break;
                case "discovery_timeout":
                    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double t) && t > 0 && t <= 30)
                        s.DiscoveryTimeoutSeconds = t;
                    break;
                case "sleep_fade":
                    if (int.TryParse(value, out int secs) && secs >= 2 && secs <= 300) { s.SleepFade = true; s.SleepFadeSeconds = secs; }
                    else s.SleepFade = IsOn(value);
                    break;
                case "sleep_end": s.SleepEndStop = value.Equals("stop", StringComparison.OrdinalIgnoreCase); break;
                case "tray": s.ShowTray = IsOn(value); break;
                case "db_offset":
                    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double db)) s.DbOffset = db;
                    break;
                case "window_left": s.WindowLeft = Num(value, double.NaN); break;
                case "window_top": s.WindowTop = Num(value, double.NaN); break;
                case "window_width": s.WindowWidth = Num(value, 0); break;
                case "window_height": s.WindowHeight = Num(value, 0); break;
                case "window_max": s.WindowMaximized = IsOn(value); break;
                case "split": s.Split = Num(value, 0); break;
                case "manual":
                    if (value.Length > 0) s.ManualPlayers.Add(value);
                    break;
            }
        }
        if (s.Port <= 0 || s.Port > 65535) s.Port = 11000;
        return s;
    }

    static readonly object WriteGate = new();

    public static void Save(AppSettings s)
    {
        lock (WriteGate)
            Write(s);
    }

    static void Write(AppSettings s)
    {
        string path = FilePath;
        string? dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) throw new IOException("settings path has no directory");
        Directory.CreateDirectory(dir);
        // Write aside, then replace. A crash or a lock error leaves the previous file in place.
        string tmp = path + ".tmp";
        File.WriteAllLines(tmp, Lines(s));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>False when the disk is locked or not writable. Never throws for those errors.</summary>
    public static bool TrySave(AppSettings s)
    {
        try
        {
            Save(s);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static List<string> Lines(AppSettings s)
    {
        var lines = new List<string>
        {
            "host = " + s.Host.Trim(),
            "port = " + s.Port.ToString(CultureInfo.InvariantCulture),
            "discovery = " + (s.Discovery ? "on" : "off"),
            "discovery_timeout = " + s.DiscoveryTimeoutSeconds.ToString("0.##", CultureInfo.InvariantCulture),
            "sleep_fade = " + (s.SleepFade ? s.SleepFadeSeconds.ToString(CultureInfo.InvariantCulture) : "off"),
            "sleep_end = " + (s.SleepEndStop ? "stop" : "pause"),
            "tray = " + (s.ShowTray ? "on" : "off"),
            "db_offset = " + s.DbOffset.ToString("0.##", CultureInfo.InvariantCulture),
        };
        if (s.WindowWidth > 0 && s.WindowHeight > 0 && !double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop))
        {
            lines.Add("window_left = " + s.WindowLeft.ToString("0", CultureInfo.InvariantCulture));
            lines.Add("window_top = " + s.WindowTop.ToString("0", CultureInfo.InvariantCulture));
            lines.Add("window_width = " + s.WindowWidth.ToString("0", CultureInfo.InvariantCulture));
            lines.Add("window_height = " + s.WindowHeight.ToString("0", CultureInfo.InvariantCulture));
            lines.Add("window_max = " + (s.WindowMaximized ? "on" : "off"));
        }
        if (s.Split > 0) lines.Add("split = " + s.Split.ToString("0.###", CultureInfo.InvariantCulture));
        foreach (string manual in s.ManualPlayers)
        {
            string value = manual.Trim();
            if (value.Length > 0) lines.Add("manual = " + value);
        }
        return lines;
    }

    static double Num(string value, double fallback)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : fallback;

    static bool IsOn(string value)
        => value.Equals("on", StringComparison.OrdinalIgnoreCase)
        || value.Equals("true", StringComparison.OrdinalIgnoreCase)
        || value == "1";
}
