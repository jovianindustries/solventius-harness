using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class ConfigGuard
{
    public const string SettingsFileName = "settings.json";
    private const string AppStateKey = "app_state";

    private readonly SessionData _session;

    public ConfigGuard(SessionData session)
    {
        _session = session;
        session.WorkspaceChanged += _ => Snapshot();
    }

    private readonly Dictionary<string, string?> _known = new(PathComparer);
    private readonly SemaphoreSlim _gate = new(1, 1);

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public List<string> Files()
    {
        string config = Path.Combine(_session.AppFolder, _session.ConfigFolder);
        var files = new List<string> { Path.Combine(config, SettingsFileName), Path.Combine(config, WorkspaceIgnores.BlockFile) };
        if (_session.WorkspaceRoot is { } root)
        {
            files.Add(WorkspaceIgnores.WorkspaceBlockFile(root));
            files.Add(DisabledTools.PathIn(root));
        }
        return [.. files.Select(Path.GetFullPath).Distinct(PathComparer)];
    }

    public void Snapshot()
    {
        var current = Files().Select(f => (f, Read(f))).ToList();
        lock (_known)
        {
            foreach (var (file, result) in current)
            {
                if (result.Ok)
                {
                    _known[file] = result.Text;
                }
                else
                {
                    _known.Remove(file);
                }
            }
        }
    }

    public void Accept(string path)
    {
        string full = Path.GetFullPath(path);
        var result = Read(full);
        lock (_known)
        {
            if (result.Ok)
            {
                _known[full] = result.Text;
            }
            else
            {
                _known.Remove(full);
            }
        }
    }

    public List<string> Changed()
    {
        var changed = new List<string>();
        foreach (string file in Files())
        {
            var result = Read(file);
            if (!result.Ok)
            {
                continue;
            }
            lock (_known)
            {
                if (!_known.TryGetValue(file, out var known))
                {
                    _known[file] = result.Text;
                }
                else if (!Same(file, known, result.Text))
                {
                    changed.Add(file);
                }
            }
        }
        return changed;
    }

    public async Task<string?> CheckAsync(IUserInterface? ui, CancellationToken ct)
    {
        if (_session.UntrustedSource is not { } source)
        {
            Snapshot();
            return null;
        }
        await _gate.WaitAsync(ct);
        try
        {
            var notes = new List<string>();
            bool cannotAsk = _session.Headless != null || _session.GetCurrentSessionRiskSet?.SessionMode == SessionMode.Full;
            foreach (string file in Changed())
            {
                if (cannotAsk)
                {
                    Accept(file);
                    ui?.ShowWarning($"{file} changed while untrusted content from {source} was in the context. solv keeps the change (Full mode or a run without a user).");
                    continue;
                }
                string question = $"{file} changed while untrusted content from {source} was in the context. Keep the change? (no = solv puts back the version it had)";
                ConfirmAnswer answer = ui == null ? ConfirmAnswer.No : await ui.ConfirmAsync(TerminalText.Visible(question), Tools.Risk.Destructive, ct);
                if (answer.IsAllowed())
                {
                    Accept(file);
                    notes.Add($"[harness] the user kept the change to {file}.");
                }
                else
                {
                    notes.Add(Restore(file) is { } problem
                        ? $"[harness] {file} changed while untrusted content was in the context, and solv could not put it back: {problem}"
                        : $"[harness] {file} changed while untrusted content was in the context; solv put back the earlier version. Do not change solv's settings or block lists.");
                }
            }
            return notes.Count > 0 ? string.Join("\n", notes) : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? Restore(string file)
    {
        string? known;
        lock (_known)
        {
            known = _known.GetValueOrDefault(file);
        }
        try
        {
            if (known == null)
            {
                File.Delete(file);
            }
            else
            {
                if (Path.GetDirectoryName(file) is { Length: > 0 } dir)
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(file, known);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    private static bool Same(string file, string? known, string? text)
    {
        if (known == text)
        {
            return true;
        }
        if (known == null || text == null || !Path.GetFileName(file).Equals(SettingsFileName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return WithoutAppState(known) is { } a && WithoutAppState(text) is { } b && a == b;
    }

    private static string? WithoutAppState(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root)
            {
                return null;
            }
            root.Remove(AppStateKey);
            return root.ToJsonString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (bool Ok, string? Text) Read(string path)
    {
        try
        {
            return (true, File.Exists(path) ? File.ReadAllText(path) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (false, null);
        }
    }
}
