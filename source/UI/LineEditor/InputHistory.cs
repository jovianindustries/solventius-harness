using System.Text;

namespace SolventiusHarness.UI.LineEditor;

public class InputHistory
{
    public const int MaxEntries = 500;

    private readonly List<string> _entries = [];
    private readonly string? _file;
    private int _position;
    private string _draft = "";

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
            if (File.Exists(_file))
            {
                _entries.AddRange(File.ReadAllLines(_file).Where(l => l.Length > 0).TakeLast(MaxEntries).Select(Decode));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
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
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.AppendAllLines(_file, [Encode(entry)]);
            var lines = File.ReadAllLines(_file);
            if (lines.Length > MaxEntries * 2)
            {
                File.WriteAllLines(_file, lines.TakeLast(MaxEntries));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
