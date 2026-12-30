using SolventiusHarness.Core;
using SolventiusHarness.UI;

namespace SolventiusHarness.Mcp;

public static class McpCommands
{
    public static async Task RunAsync(string request, McpManager mcp, IUserInterface ui, Func<Task> save, CancellationToken ct, string? credentialsPath = null)
    {
        var parts = request.Split(' ', 2, StringSplitOptions.TrimEntries);
        string action = parts[0];
        string value = parts.Length > 1 ? parts[1] : "";
        bool saved = false;
        Dictionary<string, McpServerConfig>? snapshot = null;
        try
        {
            switch (action)
            {
                case "add":
                    mcp.EditSettings(servers => snapshot = new Dictionary<string, McpServerConfig>(servers));
                    var wizard = new McpWizard(mcp, ui) { CredentialsPath = credentialsPath ?? Credentials.DefaultPath };
                    if (await wizard.RunAsync(ct) is { } name)
                    {
                        await save();
                        saved = true;
                        snapshot = null;
                        var addApply = mcp.ApplySettingsAsync(CancellationToken.None);
                        await Task.WhenAny(addApply, Task.Delay(mcp.CommandWait, ct));
                        if (!addApply.IsCompleted)
                        {
                            ui.ShowInfo($"Saved {name} in settings.json. It is still connecting; its tools come with your next message when it is ready.");
                            _ = addApply.ContinueWith(_ =>
                            {
                                if (EnableResult(mcp, name) is { } result)
                                {
                                    mcp.Notify(result.Text);
                                }
                            }, TaskScheduler.Default);
                            break;
                        }
                        await addApply;
                        ui.ShowInfo($"Saved {name} in settings.json. Its tools come with your next message.\n{mcp.Describe()}");
                        if (mcp.ManyToolsWarning() is { } many)
                        {
                            ui.ShowWarning(many);
                        }
                    }
                    break;
                case "retry":
                    ui.ShowInfo(await mcp.RetryAsync(value, ct));
                    break;
                case "remove":
                    var key = mcp.FindKey(value);
                    if (key is null)
                    {
                        ui.ShowError($"No MCP server is called {value}.");
                        return;
                    }
                    var answer = (await ui.AskAsync($"Remove the MCP server {key}? Its tools go away. [y/N]", ct))?.Trim().ToLowerInvariant();
                    if (answer is not ("y" or "yes" or "da"))
                    {
                        ui.ShowInfo("Nothing removed.");
                        return;
                    }
                    mcp.EditSettings(servers =>
                    {
                        snapshot = new Dictionary<string, McpServerConfig>(servers);
                        servers.Remove(key);
                    });
                    await save();
                    saved = true;
                    snapshot = null;
                    await mcp.ApplySettingsAsync(ct);
                    ui.ShowInfo($"Removed {key}. A token you saved for it stays in .solv/.credentials.");
                    break;
                case "disable":
                case "enable":
                    var serverKey = mcp.FindKey(value);
                    if (serverKey is null)
                    {
                        ui.ShowError($"No MCP server is called {value}.");
                        return;
                    }
                    bool disable = action == "disable";
                    bool changed = false;
                    mcp.EditSettings(servers =>
                    {
                        if (servers[serverKey].Disabled != disable)
                        {
                            snapshot = new Dictionary<string, McpServerConfig>(servers);
                            servers[serverKey] = servers[serverKey] with { Disabled = disable };
                            changed = true;
                        }
                    });
                    if (!changed)
                    {
                        ui.ShowInfo(disable ? $"{serverKey} is already disabled." : $"{serverKey} is already enabled.");
                        return;
                    }
                    await save();
                    saved = true;
                    snapshot = null;
                    if (disable)
                    {
                        await mcp.ApplySettingsAsync(ct);
                        ui.ShowInfo($"Disabled {serverKey}. Its tools are gone until /mcp enable {serverKey}.");
                        break;
                    }
                    var apply = mcp.ApplySettingsAsync(CancellationToken.None);
                    await Task.WhenAny(apply, Task.Delay(mcp.CommandWait, ct));
                    if (!apply.IsCompleted)
                    {
                        ui.ShowInfo($"Enabled {serverKey}. It is still connecting; its tools come with your next message when it is ready.");
                        _ = apply.ContinueWith(_ =>
                        {
                            if (EnableResult(mcp, serverKey) is { } result)
                            {
                                mcp.Notify(result.Text);
                            }
                        }, TaskScheduler.Default);
                        break;
                    }
                    await apply;
                    if (EnableResult(mcp, serverKey) is { } done)
                    {
                        if (done.Connected)
                        {
                            ui.ShowInfo(done.Text);
                        }
                        else
                        {
                            ui.ShowWarning(done.Text);
                        }
                    }
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            ui.ShowInfo(saved ? "Stopped connecting. Your change was already saved in settings.json." : "Stopped. Nothing more was saved.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (snapshot != null)
            {
                mcp.EditSettings(servers =>
                {
                    servers.Clear();
                    foreach (var (k, v) in snapshot)
                    {
                        servers[k] = v;
                    }
                });
            }
            ui.ShowError($"Could not save settings.json: {e.Message}");
        }
    }

    private static (bool Connected, string Text)? EnableResult(McpManager mcp, string serverKey)
    {
        var server = mcp.Find(serverKey);
        return server?.Status switch
        {
            null or McpStatus.Off or McpStatus.Connecting => null,
            McpStatus.Connected => (true, $"Enabled {serverKey}: {server.Tools.Count} tool(s). They come with your next message."),
            _ => (false, $"Enabled {serverKey}, but it did not connect: {server.Error ?? "unknown error"}. /mcp retry {serverKey} tries again.")
        };
    }
}
