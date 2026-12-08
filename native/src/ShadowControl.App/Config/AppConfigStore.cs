using System.Text.Json;

namespace ShadowControl.App.Config;

public sealed class AppConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();

    public string AppDataDirectory { get; }
    public string ConfigFilePath { get; }
    public string FlexiKeyFilePath { get; }
    public string WebView2UserDataDirectory { get; }

    public AppConfigStore(string? baseDirectory = null)
    {
        AppDataDirectory = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ShadowControl");

        ConfigFilePath = Path.Combine(AppDataDirectory, "config.json");
        FlexiKeyFilePath = Path.Combine(AppDataDirectory, "flexikey.json");
        WebView2UserDataDirectory = Path.Combine(AppDataDirectory, "WebView2");
    }

    public AppConfig LoadConfig()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    string json = File.ReadAllText(ConfigFilePath);
                    AppConfig? parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                    if (parsed is not null)
                    {
                        parsed.EnsureDefaults();
                        return parsed;
                    }
                }
            }
            catch
            {
                // Fall back to defaults on corrupted config file rather than blocking launch.
            }

            AppConfig def = AppConfig.CreateDefault();
            def.EnsureDefaults();
            return def;
        }
    }

    public void SaveConfig(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.EnsureDefaults();

        lock (_gate)
        {
            Directory.CreateDirectory(AppDataDirectory);
            string json = JsonSerializer.Serialize(config, JsonOptions);
            string tempPath = ConfigFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
        }
    }

    public JsonElement? LoadFlexiKeyState()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(FlexiKeyFilePath))
                {
                    return null;
                }

                string json = File.ReadAllText(FlexiKeyFilePath);
                using JsonDocument doc = JsonDocument.Parse(json);
                return doc.RootElement.Clone();
            }
            catch
            {
                return null;
            }
        }
    }

    public void SaveFlexiKeyState(JsonElement state)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(AppDataDirectory);
            string json = JsonSerializer.Serialize(state, JsonOptions);
            string tempPath = FlexiKeyFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FlexiKeyFilePath, overwrite: true);
        }
    }

    public void ResetFlexiKeyState()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(FlexiKeyFilePath))
                {
                    File.Delete(FlexiKeyFilePath);
                }
            }
            catch
            {
                // Best effort cleanup.
            }
        }
    }
}
