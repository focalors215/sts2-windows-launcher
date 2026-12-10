using System.Text.Json;
using Sts2Launcher.Core.IO;
using Sts2Launcher.Core.Steam;

namespace Sts2Launcher.Core.Llm;

/// <summary>AI service settings; the API key is encrypted separately.</summary>
public sealed class LlmSettingsStore(string folder, ISecretProtector protector)
{
    private string SettingsFile => Path.Combine(folder, "settings.json");
    private SecretFile Key => new(Path.Combine(folder, "apikey.dat"), protector);

    public LlmConfig Load()
    {
        try
        {
            if (File.Exists(SettingsFile)) return JsonSerializer.Deserialize<LlmConfig>(File.ReadAllText(SettingsFile)) ?? new();
        }
        catch (JsonException)
        {
        }
        return new LlmConfig();
    }

    public void Save(LlmConfig config)
    {
        Directory.CreateDirectory(folder);
        FileUtil.WriteAllTextAtomic(SettingsFile, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
    }

    public string? LoadKey() => Key.Load();

    public bool HasKey => Key.Exists;

    public void SaveKey(string key) => Key.Save(key.Trim());

    public void ClearKey() => Key.Clear();
}
