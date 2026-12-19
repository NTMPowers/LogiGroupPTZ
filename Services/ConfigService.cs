using System;
using System.IO;
using System.Text.Json;
using LogiGroupPTZ.Models;

namespace LogiGroupPTZ.Services;

public static class ConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOpts);
                if (cfg != null)
                {
                    if (cfg.LayoutVersion < 7)
                    {
                        cfg.LayoutVersion = 7;
                        cfg.AlwaysOnTop = false;
                        cfg.HomeOnStartup = false;
                        cfg.WindowWidth = null;
                        cfg.WindowHeight = null;
                        Save(cfg);
                    }
                    return cfg;
                }
            }
        }
        catch { }
        return new AppConfig();
    }

    public static void Save(AppConfig config)
    {
        string tmp = ConfigPath + ".tmp";
        string json = JsonSerializer.Serialize(config, JsonOpts);
        File.WriteAllText(tmp, json);
        File.Move(tmp, ConfigPath, overwrite: true);
    }
}
