using System.IO;
using System.Text.Json;

namespace GeminiDesk.Services;

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public bool EnableCopilotKey { get; set; } = true;
    public bool EnableAltShiftSpace { get; set; } = true;

    public double FullWidth { get; set; } = 1280;
    public double FullHeight { get; set; } = 860;
    public double? FullLeft { get; set; }
    public double? FullTop { get; set; }
    public bool FullMaximized { get; set; }

    public double MiniWidth { get; set; } = 560;
    public double MiniHeight { get; set; } = 720;
    public bool MiniTopmost { get; set; } = true;

    public double? PillLeft { get; set; }
    public double? PillTop { get; set; }

    public double ZoomFactor { get; set; } = 1.0;

    public string? AgentWorkspaceDir { get; set; }
    public string? AgentModel { get; set; }
    public string? AgentThoughtLevel { get; set; }
    public string? AgentMode { get; set; } = "default";

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsPath))
            {
                var json = File.ReadAllText(AppPaths.SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                    return loaded;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to load settings.json; falling back to defaults.", ex);
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            var json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(AppPaths.SettingsPath, json);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save settings.json.", ex);
        }
    }
}
