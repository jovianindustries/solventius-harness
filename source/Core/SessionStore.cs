using System.Security.Cryptography;
using System.Text.Json;

namespace SolventiusHarness.Core;

public class SessionRecord
{
    public string Id { get; set; } = "";
    public string? Title { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset Updated { get; set; }
    public string? Model { get; set; }
    public string? Workspace { get; set; }
    public bool Untrusted { get; set; }
    public List<Message> Messages { get; set; } = [];
}

public sealed class SessionStore
{
    public const string Extension = ".json";
    public const string FolderName = "history";
    public const int IdLength = 8;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, string> _titles = [];

    public SessionStore(string folder)
    {
        Folder = folder;
    }

    public string Folder { get; }
    public event Action<SessionRecord>? Saved;
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public static string NewId()
    {
        return RandomNumberGenerator.GetHexString(IdLength, lowercase: true);
    }

    public static bool IsIdPrefix(string? text)
    {
        return !string.IsNullOrEmpty(text) && text.Length <= IdLength && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    public string PathOf(string id)
    {
        return Path.Combine(Folder, id + Extension);
    }

    public string? Save(SessionRecord record)
    {
        try
        {
            lock (_lock)
            {
                if (_titles.TryGetValue(record.Id, out var title))
                {
                    record.Title ??= title;
                }
                Write(record);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
        Saved?.Invoke(record);
        return null;
    }

    public void SetTitle(string id, string title)
    {
        try
        {
            lock (_lock)
            {
                _titles[id] = title;
                if (Read(PathOf(id)) is { } record && record.Title != title)
                {
                    record.Title = title;
                    Write(record);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public string? Delete(string id)
    {
        try
        {
            lock (_lock)
            {
                _titles.Remove(id);
                File.Delete(PathOf(id));
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    public SessionRecord? Find(string idOrPrefix)
    {
        var text = idOrPrefix.Trim().ToLowerInvariant();
        if (!IsIdPrefix(text) || !Directory.Exists(Folder))
        {
            return null;
        }
        var matches = Directory.GetFiles(Folder, text + "*" + Extension);
        return matches.Length == 1 ? Read(matches[0]) : null;
    }

    public List<SessionRecord> List()
    {
        if (!Directory.Exists(Folder))
        {
            return [];
        }
        return Directory.GetFiles(Folder, "*" + Extension)
            .Select(Read)
            .OfType<SessionRecord>()
            .OrderByDescending(r => r.Updated)
            .ToList();
    }

    public int RemoveOlderThan(int days)
    {
        if (days <= 0 || !Directory.Exists(Folder))
        {
            return 0;
        }
        var cutoff = Clock() - TimeSpan.FromDays(days);
        int removed = 0;
        foreach (var file in Directory.GetFiles(Folder, "*" + Extension).Concat(Directory.GetFiles(Folder, "*.tmp")))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                    removed++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        return removed;
    }

    private void Write(SessionRecord record)
    {
        Directory.CreateDirectory(Folder);
        var path = PathOf(record.Id);
        var temp = path + ".tmp";
        using (var stream = OwnerOnly.Create(temp))
        {
            JsonSerializer.Serialize(stream, record, Json.Api.SessionRecord);
        }
        File.Move(temp, path, overwrite: true);
    }

    private static SessionRecord? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var record = JsonSerializer.Deserialize(stream, Json.Api.SessionRecord);
            return record is { Id.Length: > 0 } && IsIdPrefix(record.Id) ? record : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
