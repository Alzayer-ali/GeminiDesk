using System.IO;

namespace GeminiDesk.Services;

public enum StartupMode
{
    Full,
    Pill,
    PillPreview,
    Tray
}

public static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GeminiDesk");

    public static string LogsDirectory { get; } = Path.Combine(DataDirectory, "logs");

    public static string WebView2UserDataFolder { get; } = Path.Combine(DataDirectory, "WebView2Data");

    public static string ExtensionsDirectory { get; } = Path.Combine(DataDirectory, "extensions");

    public static string UserCssPath { get; } = Path.Combine(DataDirectory, "custom.css");

    public static string SettingsPath { get; } = Path.Combine(DataDirectory, "settings.json");

    public static string BundledCssPath { get; } = Path.Combine(AppContext.BaseDirectory, "custom.css");

    public static string AgentUiDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "AgentUI");

    public static string IconPath { get; } = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(WebView2UserDataFolder);
        Directory.CreateDirectory(ExtensionsDirectory);
    }
}

public sealed record AttachmentItem(
    string FileName,
    string MimeType,
    byte[] Data,
    string? SourcePath = null)
{
    public bool IsImage => MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    public static AttachmentItem FromPngBytes(byte[] pngBytes, string? fileName = null)
    {
        var name = string.IsNullOrWhiteSpace(fileName)
            ? $"image-{DateTime.Now:HHmmss}.png"
            : fileName;
        return new AttachmentItem(name, "image/png", pngBytes);
    }

    public static AttachmentItem FromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path is required.", nameof(filePath));

        var bytes = File.ReadAllBytes(filePath);
        var name = Path.GetFileName(filePath);
        var mime = GuessMimeType(Path.GetExtension(filePath));
        return new AttachmentItem(name, mime, bytes, filePath);
    }

    public static string GuessMimeType(string? extension)
    {
        return (extension ?? string.Empty).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".svg" => "image/svg+xml",
            ".pdf" => "application/pdf",
            ".txt" or ".log" => "text/plain",
            ".md" => "text/markdown",
            ".json" => "application/json",
            ".csv" => "text/csv",
            ".xml" => "application/xml",
            ".html" or ".htm" => "text/html",
            ".js" or ".mjs" => "text/javascript",
            ".ts" => "text/typescript",
            ".cs" or ".py" or ".java" or ".cpp" or ".c" or ".h" or ".rs" or ".go" => "text/plain",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".mp4" => "video/mp4",
            ".zip" => "application/zip",
            _ => "application/octet-stream"
        };
    }
}
