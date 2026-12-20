using System.Text.Encodings.Web;
using System.Text.Json;

namespace SolventiusHarness.Core;

public static class Credentials
{
    public const string FileName = ".credentials";
    public static readonly string DefaultPath = Path.Combine(AppFolder.Current, AppFolder.ConfigFolder, FileName);

    private static readonly Lock _lock = new();
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(5);

    public static string? Read(string path, string? backendId)
    {
        if (string.IsNullOrWhiteSpace(backendId))
        {
            return null;
        }

        lock (_lock)
        {
            var all = Load(path);
            return all.FirstOrDefault(pair => pair.Key.Equals(backendId, StringComparison.OrdinalIgnoreCase)).Value;
        }
    }

    public static void Save(string path, string backendId, string? key)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var fileLock = AcquireFileLock(path);
            var all = Load(path, throwOnError: true);
            foreach (var existing in all.Keys.Where(k => k.Equals(backendId, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                all.Remove(existing);
            }
            if (!string.IsNullOrEmpty(key))
            {
                all[backendId] = key;
                Secrets.Add(key);
            }

            var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = OwnerOnly.Create(tempPath))
                using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                {
                    writer.WriteStartObject();
                    foreach (var (id, value) in all)
                    {
                        writer.WriteString(id, value);
                    }
                    writer.WriteEndObject();
                }
                File.Move(tempPath, path, true);
            }
            catch
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
                throw;
            }
            OwnerOnly.Restrict(path);
            Hide(path);
        }
    }

    private static void Hide(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void RegisterSecrets(string path)
    {
        lock (_lock)
        {
            Load(path);
        }
    }

    private static Dictionary<string, string> Load(string path, bool throwOnError = false)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }
            var all = JsonSerializer.Deserialize(File.ReadAllText(path), Json.Api.DictionaryStringString) ?? [];
            foreach (var value in all.Values)
            {
                Secrets.Add(value);
            }
            return all;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            if (throwOnError)
            {
                throw new IOException($"Could not read {path} ({e.Message}). The key was not saved, so the keys already in the file are kept.", e);
            }
            return [];
        }
    }

    private static FileStream AcquireFileLock(string path)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (waited.Elapsed < LockWait)
            {
                Thread.Sleep(50);
            }
        }
    }
}
