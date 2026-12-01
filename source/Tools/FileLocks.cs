namespace SolventiusHarness.Tools;

public sealed class FileLocks
{
    private static readonly StringComparison Comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private readonly List<string> _held = [];
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<IDisposable> AcquireAsync(string path, CancellationToken ct)
    {
        string key = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (true)
        {
            Task changed;
            lock (_held)
            {
                if (!_held.Any(held => Overlaps(held, key)))
                {
                    _held.Add(key);
                    return new Release(this, key);
                }
                changed = _changed.Task;
            }
            await changed.WaitAsync(ct);
        }
    }

    private static bool Overlaps(string a, string b)
    {
        return a.Equals(b, Comparison) || IsInside(a, b) || IsInside(b, a);
    }

    private static bool IsInside(string path, string folder)
    {
        return path.Length > folder.Length && path.StartsWith(folder, Comparison) && path[folder.Length] is var c && (c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar);
    }

    private sealed class Release(FileLocks owner, string key) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0)
            {
                return;
            }
            TaskCompletionSource changed;
            lock (owner._held)
            {
                owner._held.Remove(key);
                changed = owner._changed;
                owner._changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            changed.TrySetResult();
        }
    }
}
