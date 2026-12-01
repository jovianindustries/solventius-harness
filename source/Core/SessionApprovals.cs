using System.Collections;

namespace SolventiusHarness.Core;

public sealed class SessionApprovals : IEnumerable<string>
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    public void Add(string key)
    {
        lock (_lock)
        {
            _keys.Add(key);
        }
    }

    public bool Contains(string key)
    {
        lock (_lock)
        {
            return _keys.Contains(key);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _keys.Clear();
        }
    }

    public List<string> Sorted()
    {
        lock (_lock)
        {
            return [.. _keys.Order(StringComparer.Ordinal)];
        }
    }

    public List<string> Remove(Func<List<string>, List<string>> pick)
    {
        lock (_lock)
        {
            List<string> removed = pick([.. _keys.Order(StringComparer.Ordinal)]);
            removed.ForEach(key => _keys.Remove(key));
            return removed;
        }
    }

    public IEnumerator<string> GetEnumerator()
    {
        return Sorted().GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}
