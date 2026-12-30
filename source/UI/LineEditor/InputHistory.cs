using System.Text;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.UI.LineEditor;

public class InputHistory
{
    public const int MaxEntries = 500;
    public const int MaxFileBytes = 4 * 1024 * 1024;

    private readonly List<string> _entries = [];
    private readonly string? _file;
    private int _position;
    private string _draft = "";
    private int _fileLines;

    public InputHistory(string? file = null)
    {
        _file = file;
        Load();
        _position = _entries.Count;
    }

    public IReadOnlyList<string> Entries => _entries;

    public void Add(string entry)
    {
        _position = _entries.Count;
        if (string.IsNullOrWhiteSpace(entry) || (_entries.Count > 0 && _entries[^1] == entry))
        {
            return;
        }

        _entries.Add(entry);
        if (_entries.Count > MaxEntries)
        {
            _entries.RemoveRange(0, _entries.Count - MaxEntries);
        }
        _position = _entries.Count;
        Append(entry);
    }

    public string? Previous(string current)
    {
        if (_position == 0)
        {
            return null;
        }
        if (_position == _entries.Count)
        {
            _draft = current;
        }
        _position--;
        return _entries[_position];
    }

    public string? Next()
    {
        if (_position >= _entries.Count)
        {
            return null;
        }
        _position++;
        return _position == _entries.Count ? _draft : _entries[_position];
    }

    public void ResetPosition()
    {
        _position = _entries.Count;
    }

    public int Search(string query, int before)
    {
        if (query.Length == 0)
        {
            return -1;
        }
        for (int i = Math.Min(before, _entries.Count) - 1; i >= 0; i--)
        {
            if (_entries[i].Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    public static string Encode(string entry)
    {
        return entry.Replace("\\", "\\\\").Replace("\r", "").Replace("\n", "\\n");
    }

    public static string Decode(string line)
    {
        var result = new StringBuilder();
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\' && i + 1 < line.Length)
            {
                result.Append(line[i + 1] == 'n' ? '\n' : line[i + 1]);
                i++;
            }
            else
            {
                result.Append(line[i]);
            }
        }
        return result.ToString();
    }

    private void Load()
    {
        if (_file is null)
        {
            return;
        }
        try
        {
            if (!File.Exists(_file) || ToolContext.IsLink(_file))
            {
                return;
            }
            var tail = new Queue<string>(MaxEntries + 1);
            using var stream = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length > MaxFileBytes)
            {
                stream.Seek(-MaxFileBytes, SeekOrigin.End);
            }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (stream.Position > 0)
            {
                reader.ReadLine();
            }
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length == 0)
                {
                    continue;
                }
                _fileLines++;
                if (tail.Count == MaxEntries)
                {
                    tail.Dequeue();
                }
                tail.Enqueue(line);
            }
            foreach (var raw in tail)
            {
                _entries.Add(Decode(raw));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private void Append(string entry)
    {
        if (_file is null)
        {
            return;
        }
        try
        {
            if (ToolContext.IsLink(_file))
            {
                return;
            }
            var dir = Path.GetDirectoryName(_file);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            if (!File.Exists(_file))
            {
                using var created = OwnerOnly.Create(_file);
                using var writer = new StreamWriter(created, new UTF8Encoding(false));
                writer.WriteLine(Encode(entry));
                _fileLines = 1;
                return;
            }
            File.AppendAllLines(_file, [Encode(entry)]);
            _fileLines++;
            if (_fileLines > MaxEntries * 2)
            {
                Compact();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private void Compact()
    {
        if (_file is null || ToolContext.IsLink(_file))
        {
            return;
        }
        string temp = $"{_file}.{Guid.NewGuid():N}.tmp";
        try
        {
            var lines = new Queue<string>(MaxEntries + 1);
            using (var stream = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (stream.Length > MaxFileBytes)
                {
                    stream.Seek(-MaxFileBytes, SeekOrigin.End);
                }
                using var reader = new StreamReader(stream, Encoding.UTF8);
                if (stream.Position > 0)
                {
                    reader.ReadLine();
                }
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    if (line.Length == 0)
                    {
                        continue;
                    }
                    if (lines.Count == MaxEntries)
                    {
                        lines.Dequeue();
                    }
                    lines.Enqueue(line);
                }
            }
            using (var stream = OwnerOnly.Create(temp))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                foreach (var line in lines)
                {
                    writer.WriteLine(line);
                }
            }
            File.Move(temp, _file, overwrite: true);
            _fileLines = lines.Count;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch
            {
            }
        }
    }
}
