using Microsoft.Win32;

namespace GeminiDesk.Services;

public static class AutostartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "GeminiDesk";
    private const string OfficialGeminiValueName = "Gemini";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var value = key?.GetValue(AppValueName) as string;
            return !string.IsNullOrWhiteSpace(value);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to read Autostart registry value.", ex);
            return false;
        }
    }

    public static void SetEnabled(bool enabled, bool startInTray = true)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    AppLogger.Warn("Cannot enable Autostart: Environment.ProcessPath is empty.");
                    return;
                }

                string cmd = startInTray ? $"\"{exePath}\" --tray" : $"\"{exePath}\"";
                key.SetValue(AppValueName, cmd, RegistryValueKind.String);
                AppLogger.Info($"Enabled Windows startup for GeminiDesk: {cmd}");
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
                AppLogger.Info("Disabled Windows startup for GeminiDesk.");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to set Autostart={enabled}.", ex);
        }
    }

    /// <summary>
    /// Reads the official Google Gemini Windows startup command if present (read-only).
    /// </summary>
    public static string? GetOfficialGeminiStartupCommand()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(OfficialGeminiValueName) as string;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not read official Gemini startup entry: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Removes the official Google Gemini Windows startup entry.
    /// Not called automatically — invoke only during explicit user-approved cutover.
    /// </summary>
    public static bool DisableOfficialGeminiStartup()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return false;

            if (key.GetValue(OfficialGeminiValueName) is null)
                return false;

            key.DeleteValue(OfficialGeminiValueName, throwOnMissingValue: false);
            AppLogger.Info("Disabled official Google Gemini startup entry.");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to disable official Google Gemini startup entry.", ex);
            return false;
        }
    }
}
