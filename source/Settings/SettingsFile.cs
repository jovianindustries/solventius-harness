using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness;

public static class SettingsFile
{
    public static readonly string DefaultPath = Path.Combine(AppFolder.Current, AppFolder.ConfigFolder, ConfigGuard.SettingsFileName);

    public static event Action<string>? Saved;

    public static async Task<(HarnessSettings? Settings, bool Created, Error Error)> LoadOrCreateAsync(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                var defaults = NewDefaults();
                await SaveAsync(defaults, path);
                CreateSkillsFolder(path);
                return (defaults, true, Error.None);
            }
            var text = await File.ReadAllTextAsync(path);
            var settings = JsonSerializer.Deserialize(text, Json.Settings.HarnessSettings);
            if (settings is null)
            {
                return (null, false, Error.InvalidSettingsFile(path, "the file contains null"));
            }

            if (JsonNode.Parse(text)?["user_settings"] is null)
            {
                File.Move(path, path + ".old", true);
                var defaults = NewDefaults();
                await SaveAsync(defaults, path);
                return (defaults, true, Error.None);
            }

            settings.AppState ??= new AppState();
            settings.AppState.ModelThinking ??= [];
            settings.AppState.ModelAutoCompact ??= [];
            settings.UserSettings.UserModels ??= [];
            settings.UserSettings.McpServers ??= [];
            Remember(path, JsonSerializer.Serialize(settings, Json.Settings.HarnessSettings));
            if (AddCostPages(settings))
            {
                await SaveAsync(settings, path);
            }
            return (settings, false, Error.None);
        }
        catch (JsonException e)
        {
            return (null, false, Error.InvalidSettingsFile(path, e.Message));
        }
        catch (UnauthorizedAccessException e)
        {
            return (null, false, Error.UnauthorizedAccess(path, e.Message));
        }
        catch (IOException e)
        {
            return (null, false, Error.UnauthorizedAccess(path, e.Message));
        }
    }

    private static void CreateSkillsFolder(string settingsPath)
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath))!, "skills"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static bool AddCostPages(HarnessSettings settings)
    {
        bool added = false;
        foreach (var backend in settings.UserSettings.Backends ?? [])
        {
            if (backend.CostPage is null && Backend.BackendProvider.DefaultCostPage(Backend.BackendProvider.KnownType(backend)) is { } page)
            {
                backend.CostPage = page;
                added = true;
            }
        }
        return added;
    }

    private static HarnessSettings NewDefaults()
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends =
                [
                    new Backends { Id = "Local", Endpoint = "http://localhost:11434/"},
                    new Backends { Id = "gemini", Endpoint = "https://generativelanguage.googleapis.com/v1beta/openai/", ApiKeyEnv = "GEMINI_API_KEY", CompactAt = 150000 },
                    new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/", ApiKeyEnv = "ANTHROPIC_API_KEY", CompactAt = 150000 },
                    new Backends { Id = "openai", Endpoint = "https://api.openai.com/v1/", ApiKeyEnv = "OPENAI_API_KEY", CompactAt = 150000 }
                ]
            }
        };
        AddCostPages(settings);
        return settings;
    }

    private static readonly SemaphoreSlim SaveGate = new(1, 1);
    private static readonly Dictionary<string, JsonNode?> LastKnown = [];

    private static void Remember(string path, string json)
    {
        lock (LastKnown)
        {
            LastKnown[Path.GetFullPath(path)] = JsonNode.Parse(json);
        }
    }

    private static JsonNode? KnownBase(string path)
    {
        lock (LastKnown)
        {
            return LastKnown.GetValueOrDefault(Path.GetFullPath(path))?.DeepClone();
        }
    }

    public static async Task SaveAsync(HarnessSettings settings, string path)
    {
        await SaveGate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string ours = JsonSerializer.Serialize(settings, Json.Settings.HarnessSettings);
            string text = MergeWithDisk(path, ours);
            var tempPath = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(tempPath, text);
                File.Move(tempPath, path, true);
            }
            catch
            {
                File.Delete(tempPath);
                throw;
            }
            Remember(path, ours);
            Saved?.Invoke(path);
        }
        finally
        {
            SaveGate.Release();
        }
    }

    private static string MergeWithDisk(string path, string ours)
    {
        if (KnownBase(path) is not { } known || !File.Exists(path))
        {
            return ours;
        }
        string disk;
        try
        {
            disk = File.ReadAllText(path);
            if (JsonSerializer.Deserialize(disk, Json.Settings.HarnessSettings) is not { } onDisk)
            {
                return ours;
            }
            disk = JsonSerializer.Serialize(onDisk, Json.Settings.HarnessSettings);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return ours;
        }
        var diskNode = JsonNode.Parse(disk);
        if (JsonNode.DeepEquals(diskNode, known))
        {
            return ours;
        }
        var merged = Merge(known, JsonNode.Parse(ours), diskNode);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            if (merged is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                merged.WriteTo(writer);
            }
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static JsonNode? Merge(JsonNode? known, JsonNode? ours, JsonNode? disk)
    {
        if (JsonNode.DeepEquals(ours, known))
        {
            return disk?.DeepClone();
        }
        if (JsonNode.DeepEquals(disk, known))
        {
            return ours?.DeepClone();
        }
        if (ours is JsonObject mine && disk is JsonObject theirs)
        {
            var baseObject = known as JsonObject;
            var result = new JsonObject();
            foreach (string key in mine.Select(p => p.Key).Concat(theirs.Select(p => p.Key)).Distinct())
            {
                bool inMine = mine.ContainsKey(key);
                bool inTheirs = theirs.ContainsKey(key);
                bool inBase = baseObject?.ContainsKey(key) == true;
                if (!inMine && inBase || !inTheirs && inBase && JsonNode.DeepEquals(mine[key], baseObject![key]))
                {
                    continue;
                }
                result[key] = Merge(baseObject?[key], inMine ? mine[key] : theirs[key], inTheirs ? theirs[key] : mine[key]);
            }
            return result;
        }
        return ours?.DeepClone();
    }
}
