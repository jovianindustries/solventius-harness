using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public sealed class TestWorkspace : IDisposable
{
    public string Root { get; }
    public string AppFolder { get; }
    public SessionData Session { get; } = new();
    public ToolContext Context { get; }

    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "harness-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Session.WorkspaceRoot = Root;
        AppFolder = Root + "-app";
        Session.AppFolder = AppFolder;
        Session.UserSkillsFolder = Path.Combine(Root + "-home", ".agents", "skills");
        Context = new ToolContext(new HarnessSettings(), Session, new HttpClient());
    }

    public string PathOf(string relPath)
    {
        return Path.Combine(Root, relPath);
    }

    public string Write(string relPath, string content)
    {
        var full = PathOf(relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public string WriteOutside(string content)
    {
        var name = $"outside-{Guid.NewGuid():N}";
        var full = Path.Combine(Path.GetDirectoryName(Root)!, name, "secret.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        _outside.Add(Path.GetDirectoryName(full)!);
        return $"../{name}/secret.txt";
    }

    private readonly List<string> _outside = [];

    public string Read(string relPath)
    {
        return File.ReadAllText(PathOf(relPath));
    }

    public Task<string> Run(ITool tool, object args)
    {
        return tool.RunTool(Args(args), Context, TestContext.Current.CancellationToken);
    }

    public string WriteGlobalAgentsMd(string content)
    {
        var full = Path.Combine(AppFolder, Session.ConfigFolder, "AGENTS.md");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public static Dictionary<string, JsonElement> Args(object args)
    {
        var json = JsonSerializer.Serialize(args);
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
    }

    public void Dispose()
    {
        foreach (var dir in _outside.Append(Root).Append(AppFolder).Append(Root + "-home"))
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
