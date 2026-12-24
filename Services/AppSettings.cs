using System.IO;
using System.Text.Json;

namespace GeminiDesk.Services;

public sealed class AppSettings
{
    private static readonly object SaveSync = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public bool EnableCopilotKey { get; set; } = true;
    public bool EnableCustomShortcut { get; set; } = true;
    public string QuickAskShortcut { get; set; } = "Alt+Space";
    public bool AutoRefreshOnOpen { get; set; } = true;
    public bool RunInBackground { get; set; } = true;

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
    public string Theme { get; set; } = "dark";

    public string? AgentWorkspaceDir { get; set; }
    public string? AgentModel { get; set; }
    public string? AgentThoughtLevel { get; set; }
    public string? AgentMode { get; set; } = "default";
    public List<string> PinnedAgentSessions { get; set; } = new();
    public Dictionary<string, string> RenamedAgentSessions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> RecentAgentWorkspaces { get; set; } = new();

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsPath))
            {
                var json = File.ReadAllText(AppPaths.SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.PinnedAgentSessions ??= new List<string>();
                    loaded.RenamedAgentSessions ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    loaded.RecentAgentWorkspaces ??= new List<string>();
                    return loaded;
                }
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
            lock (SaveSync)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                var json = JsonSerializer.Serialize(this, JsonOptions);
                string tmpPath = AppPaths.SettingsPath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, AppPaths.SettingsPath, overwrite: true);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save settings.json.", ex);
        }
    }

    public void RememberAgentWorkspace(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        string normalized = path.Trim().TrimEnd('\\', '/');
        if (normalized.Length == 2 && normalized[1] == ':')
            normalized += "\\";

        RecentAgentWorkspaces ??= new List<string>();
        RecentAgentWorkspaces.RemoveAll(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase));
        RecentAgentWorkspaces.Insert(0, normalized);
        if (RecentAgentWorkspaces.Count > 8)
        {
            RecentAgentWorkspaces.RemoveRange(8, RecentAgentWorkspaces.Count - 8);
        }
    }
}
