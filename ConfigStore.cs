using System.Text.Json;

namespace dsh_service_tray;

public static class ConfigStore
{
    private static readonly string ConfigPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "dsh-service-tray", "config.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static ServiceConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var config = JsonSerializer.Deserialize<ServiceConfig>(json, Options);
                if (config is not null)
                    return config;
            }
        }
        catch
        {
            // fall through to defaults
        }
        return new ServiceConfig();
    }

    public static void Save(ServiceConfig config)
    {
        var dir = System.IO.Path.GetDirectoryName(ConfigPath)!;
        Directory.CreateDirectory(dir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, Options));
    }

    public static string ConfigFilePath => ConfigPath;
}
