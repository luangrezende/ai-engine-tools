using System.Text.Json;

namespace AIEngineTools.Desktop.Localization;

// Desktop-only preferences; the hub settings file belongs to the worker and CLI as well.
public sealed record UiPreferences(string? Language)
{
    private const string FileName = "ui.json";

    public static readonly UiPreferences Empty = new((string?)null);

    public static UiPreferences Read(string dataDir)
    {
        try
        {
            var path = Path.Combine(dataDir, FileName);
            return File.Exists(path) ? JsonSerializer.Deserialize<UiPreferences>(File.ReadAllText(path)) ?? Empty : Empty;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    public void Save(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(Path.Combine(dataDir, FileName), JsonSerializer.Serialize(this));
    }
}
