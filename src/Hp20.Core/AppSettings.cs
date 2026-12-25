using System.Text.Json;

namespace Hp20.Core;

/// <summary>A reflow profile kept on the computer, with the unit it was written in.</summary>
public sealed record SavedProfile(bool Fahrenheit, ReflowStage[] Stages)
{
    public ReflowProfile In(bool fahrenheit) => ReflowProfile.FromStages([.. Stages.Select(s =>
        fahrenheit == Fahrenheit ? s : s with
        {
            Temperature = (int)Math.Round(fahrenheit ? s.Temperature * 9 / 5.0 + 32 : (s.Temperature - 32) * 5 / 9.0),
        })]);
}

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string? LastDevice { get; set; }
    public SortedDictionary<string, SavedProfile> Profiles { get; set; } = [];

    /// <summary>Reads the file. A damaged one is set aside as .bad instead of being overwritten later.</summary>
    public static AppSettings Load(string path)
    {
        if (!File.Exists(path))
            return new AppSettings();
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json);
            if (settings?.Profiles != null && settings.Profiles.Values.All(p => p?.Stages is { Length: 4 }))
                return settings;
        }
        catch (JsonException) { }
        File.Move(path, path + ".bad", true);
        return new AppSettings();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Write aside first, so that a crash cannot leave half a file.
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, Json));
        File.Move(path + ".tmp", path, true);
    }
}
