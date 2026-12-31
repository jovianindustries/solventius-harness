using System.Text;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Mcp;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness;

public static class Program
{
    static async Task Main(string[] args)
    {
        if (args.Contains(Arguments.SelfTest))
        {
            var (failed, report) = await SelfTest.RunAsync();
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine(report);
            Environment.ExitCode = failed > 0 ? 1 : 0;
            return;
        }
        if (args.Contains(Arguments.Version))
        {
            Console.WriteLine($"Solventius Harness {AppVersion.Text}");
            return;
        }
        if (OwnerOnly.RestrictFolder(Path.Combine(AppFolder.Current, AppFolder.ConfigFolder)) is { } restrictWarning)
        {
            Console.Error.WriteLine($"Warning: {restrictWarning}");
        }
        Updater.RemoveOldBinary();
        if (Array.IndexOf(args, Arguments.Update) is var updateAt and >= 0)
        {
            bool nightly = updateAt + 1 < args.Length && args[updateAt + 1].Equals(Updater.Nightly, StringComparison.OrdinalIgnoreCase);
            Environment.ExitCode = await Updater.RunAsync(Console.Out, CancellationToken.None, nightly);
            return;
        }
        HeadlessOptions? headless = null;
        if (HeadlessOptions.IsRequested(args))
        {
            (headless, string? headlessError) = HeadlessOptions.Parse(args, Console.In.ReadToEnd);
            if (headless is null)
            {
                Console.Error.WriteLine($"Error: {headlessError}");
                Environment.ExitCode = HeadlessRun.ExitError;
                return;
            }
        }
#if WEB
        if (await Web.WebSessions.RunEarlyAsync(args) is { } webExitCode)
        {
            Environment.ExitCode = webExitCode;
            return;
        }
#endif

        var sessionData = new SessionData();
        SettingsFile.Saved += sessionData.ConfigGuard.Accept;
        sessionData.History = new SessionStore(Path.Combine(sessionData.AppFolder, sessionData.ConfigFolder, SessionStore.FolderName));
        using var budget = headless is null ? null : new HeadlessBudget(headless.Timeout, headless.WallTimeout);
        IUserInterface ui = budget is not null ? new HeadlessUi(headless!.Quiet ? null : new ConsoleUi(handleCancelKey: false), budget)
            : Console.IsOutputRedirected ? new ConsoleUi() : new SpectreUi();
        if (budget is not null)
        {
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                budget.Stop();
            };
        }
        var spectreUi = ui as SpectreUi;
        ui = headless is null ? Herdr.HerdrUi.WrapIfInHerdr(ui, sessionData) : ui;
        bool inHerdr = ui is Herdr.HerdrUi;
        if (headless is not null && !File.Exists(SettingsFile.DefaultPath))
        {
            ui.ShowError(Warning.HeadlessNoSettings(SettingsFile.DefaultPath).Message);
            Environment.ExitCode = HeadlessRun.ExitError;
            return;
        }
        var (settings, created, settingsError) = await SettingsFile.LoadOrCreateAsync(SettingsFile.DefaultPath);
        if (settings is null)
        {
            ui.ShowError(settingsError.Message);
            Environment.ExitCode = 1;
            return;
        }
        if (headless is not null && created)
        {
            ui.ShowError(Warning.HeadlessNoSettings(SettingsFile.DefaultPath).Message);
            Environment.ExitCode = HeadlessRun.ExitError;
            return;
        }
        bool settingsExisted = !created;

        Credentials.RegisterSecrets(Credentials.DefaultPath);
        bool interactive = headless is null && !Console.IsInputRedirected && !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("TERM") != "dumb";
        int setupIndex = Array.IndexOf(args, Arguments.Setup);
        if (interactive && (created || setupIndex >= 0) && !args.Contains(Arguments.Help))
        {
            string? provider = setupIndex >= 0 && setupIndex + 1 < args.Length && FirstRunSetup.IsTarget(args[setupIndex + 1]) ? args[setupIndex + 1] : null;
            var defaults = settings.UserSettings.Backends;
            if (created)
            {
                ui.ShowInfo("Welcome! No settings found, so let's connect a model. Press Enter on an empty answer to skip.");
                settings.UserSettings.Backends = [];
            }
            try
            {
                bool changed = await new FirstRunSetup(settings, ui).RunAsync(provider, CancellationToken.None, firstStart: created);
                if (created && settings.UserSettings.Backends is { Count: 0 })
                {
                    settings.UserSettings.Backends = defaults;
                }
                if (changed)
                {
                    await SettingsFile.SaveAsync(settings, SettingsFile.DefaultPath);
                    ui.ShowInfo($"Settings saved to {SettingsFile.DefaultPath}. Change them later with /setup or --setup.");
                    created = false;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (created && settings.UserSettings.Backends is { Count: 0 })
                {
                    settings.UserSettings.Backends = defaults;
                }
                ui.ShowError($"Setup could not save: {e.Message}");
            }
        }

        var startupWarnings = new List<Warning>();
        if (created)
        {
            startupWarnings.Add(Warning.SettingsFileCreated(SettingsFile.DefaultPath));
        }

        if (sessionData.ApplyDefaultMode(settings.UserSettings.DefaultSessionMode) is { } modeWarning)
        {
            startupWarnings.Add(modeWarning);
        }
        if (headless is not null)
        {
            sessionData.SetSessionMode(headless.Mode);
            sessionData.Headless = headless;
            settings.UserSettings.SubAgents = headless.SubAgents;
        }
        sessionData.WorkspaceRoot ??= Directory.GetCurrentDirectory();
        var toolsRegistry = ToolRegistry.All();
        var updateCheck = settings.UserSettings.CheckForUpdates && !args.Contains(Arguments.Help) && headless is null
            ? new Updater().CheckForUpdateAsync(CancellationToken.None)
            : Task.FromResult<string?>(null);
        var logger = new Logger.Logger { IsLogEnabled = (headless is null ? settings.UserSettings.EnableLogging : !headless.NoLog) && !settings.UserSettings.Private };
        if (ui is HeadlessUi headlessUi)
        {
            headlessUi.Log = logger;
        }
        await using var mcp = new McpManager(settings.UserSettings, logger, () => sessionData.WorkspaceRoot ?? Directory.GetCurrentDirectory())
        {
            HiddenVariables = () => (settings.UserSettings.Backends ?? []).Select(b => b.ApiKeyEnv).OfType<string>().Where(n => !string.IsNullOrWhiteSpace(n)).Concat(Secrets.KnownKeyVariables)
        };
        var logFolder = Path.Combine(sessionData.AppFolder, sessionData.ConfigFolder, "logs");
        var catalog = new ModelCatalog(settings);
        if (!args.Contains(Arguments.Help))
        {
            try
            {
                startupWarnings.AddRange(await catalog.LoadAsync(budget?.Token ?? CancellationToken.None));
            }
            catch (OperationCanceledException) when (budget is { IsOver: true })
            {
                ui.ShowError("Stopped before the run started.");
                Environment.ExitCode = HeadlessRun.ExitError;
                sessionData.End();
                return;
            }
        }
        var commandHandler = new CommandHandler(settings, sessionData, catalog)
        {
            OpenUrl = Browser.TryOpen,
            SaveSettings = headless is null ? () => SettingsFile.SaveAsync(settings, SettingsFile.DefaultPath).GetAwaiter().GetResult() : null
        };
        bool updated = false;
        commandHandler.RunUpdate = async (nightly, ct) =>
        {
            if (updated)
            {
                ui.ShowInfo("Solv is already updated. Type /restart to use the new version.");
                return;
            }
            var output = new StringWriter();
            try
            {
                int code = await new Updater { RestartHint = "Type /restart to use the new version." }.UpdateAsync(output, ct, nightly);
                updated = code == 0 && output.ToString().Contains("Solv updated from");
                if (code == 0)
                {
                    ui.ShowInfo(output.ToString().TrimEnd());
                }
                else
                {
                    ui.ShowError(output.ToString().TrimEnd());
                }
            }
            catch (OperationCanceledException)
            {
                ui.ShowInfo("Update stopped. Nothing was changed.");
            }
        };
        commandHandler.RunSetup = async (provider, ct) =>
        {
            try
            {
                if (!await new FirstRunSetup(settings, ui).RunAsync(provider, ct))
                {
                    return;
                }
                await SettingsFile.SaveAsync(settings, SettingsFile.DefaultPath);
                foreach (var warning in await catalog.LoadAsync(ct))
                {
                    ui.ShowWarning(warning.Message);
                }
                ui.ShowInfo($"Settings saved to {SettingsFile.DefaultPath}.");
            }
            catch (OperationCanceledException)
            {
                ui.ShowInfo("Setup stopped. Nothing more was saved.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ui.ShowError($"Setup could not save: {e.Message}");
            }
        };
        commandHandler.McpStatus = mcp.Describe;
        commandHandler.McpTools = mcp.DescribeTools;
        commandHandler.BuiltInToolNames = () => [.. toolsRegistry.Select(t => t.Name)];
        commandHandler.McpServers = () => mcp.Servers;
        commandHandler.RunMcp = (request, ct) => McpCommands.RunAsync(request, mcp, ui, () => SettingsFile.SaveAsync(settings, SettingsFile.DefaultPath), ct);
#if WEB
        ui = Web.WebModule.Attach(args, ui, () => spectreUi?.Editor, settings, sessionData, catalog, commandHandler, logger, mcp);
#endif
        if (args.Contains(Arguments.Help))
        {
            ui.ShowInfo(commandHandler.ExecuteArguments(args, out _));
            sessionData.End();
            return;
        }
        ui = NotifyUi.WrapIfEnabled(ui, inHerdr || headless is not null ? 0 : settings.UserSettings.NotifyAfterSeconds);
        if (logger.IsLogEnabled)
        {
            ui = new Logger.TranscriptUi(ui, logger);
        }
        var agentLoop = new AgenticLoop(settings, sessionData, toolsRegistry, ui, logger, commandHandler, catalog, mcp);

        var output = commandHandler.ExecuteArguments(args, out var startHarness);
        Task cleanupTask = startHarness
            ? Task.Run(() =>
            {
                sessionData.History.RemoveOlderThan(settings.UserSettings.CleanupPeriodDays);
                Logger.Logger.RemoveOlderThan(logFolder, settings.UserSettings.CleanupPeriodDays);
                Logger.AgentLog.RemoveOlderThan(Logger.AgentLog.FolderIn(Path.Combine(sessionData.AppFolder, sessionData.ConfigFolder)), settings.UserSettings.CleanupPeriodDays);
            })
            : Task.CompletedTask;
        if (startHarness && logger.IsLogEnabled)
        {
            if (logger.Open(logFolder, sessionData.SessionId!) is { } logProblem)
            {
                startupWarnings.Add(Warning.LogFilesNotWritable(logFolder, logProblem));
            }
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception crash)
                {
                    logger.LogException(crash);
                }
            };
        }
        var mcpStart = startHarness ? mcp.StartAsync(McpManager.StartWait, budget?.Token ?? CancellationToken.None) : Task.FromResult(new List<string>());
        if (output.Length > 0)
        {
            ui.ShowInfo(output);
        }

        if (!startHarness)
        {
            if (Environment.ExitCode != 0)
            {
                startupWarnings.ForEach(w => ui.ShowWarning(w.Message));
            }
            sessionData.End();
            return;
        }
        if (!Console.IsOutputRedirected && headless is null)
        {
            Console.Clear();
        }
        spectreUi?.EnableLineEditor(new UI.LineEditor.LineEditorOptions
        {
            HistoryFile = settings.UserSettings.Private ? null : Path.Combine(sessionData.AppFolder, sessionData.ConfigFolder, "history.txt"),
            Commands = commandHandler.CommandSpecs,
            Mode = () => sessionData.GetCurrentSessionRiskSet!.SessionMode,
            Model = () => catalog.Find(settings.AppState.ActiveModel)?.Id,
            Backend = () => catalog.Find(settings.AppState.ActiveModel)?.Backend?.Label,
            Thinking = () => settings.AppState.ActiveModel is { } model ? ModelThinking.Label(settings.AppState.ModelThinking.GetValueOrDefault(model)) : null,
            Workspace = () => sessionData.WorkspaceRoot,
            Untrusted = () => sessionData.HasUntrustedInput,
            CycleMode = () => sessionData.CycleMode()
        });
        startupWarnings.ForEach(w => ui.ShowWarning(w.Message));
        await cleanupTask;
        try
        {
            foreach (var warning in await mcpStart)
            {
                ui.ShowWarning(warning);
            }
        }
        catch (OperationCanceledException) when (budget is { IsOver: true })
        {
            ui.ShowError("Stopped before the run started.");
            Environment.ExitCode = HeadlessRun.ExitError;
            sessionData.End();
            return;
        }
        if (interactive && Changelog.RecordRun(Changelog.DefaultLastVersionPath, Changelog.CurrentVersion, settingsExisted, out var previousVersion))
        {
            commandHandler.PreviousVersion = previousVersion;
            ui.ShowInfo($"Updated to {Changelog.CurrentVersion}. Type /changelog to see what's new.");
            await new RipgrepOffer(ui).OfferAsync(CancellationToken.None);
        }
        if (await Task.WhenAny(updateCheck, Task.Delay(TimeSpan.FromSeconds(2))) == updateCheck && updateCheck.IsCompletedSuccessfully && updateCheck.Result is { } newVersion)
        {
            ui.ShowInfo($"Solv {newVersion} is available. Type /update to install it.");
        }
        if (headless is not null)
        {
            Environment.ExitCode = await HeadlessRun.RunAsync(agentLoop, headless, budget!, sessionData, settings.AppState.ActiveModel, ui, logger, Console.Out);
            await mcp.DisposeAsync();
            return;
        }
        var error = await agentLoop.ExecuteLoop(CancellationToken.None);
        await mcp.DisposeAsync();
        if (!string.IsNullOrEmpty(error))
        {
            ui.ShowError(error);
        }
        if (commandHandler.RestartRequested)
        {
            spectreUi?.Editor?.StopReading();
            var restartArgs = commandHandler.RestartArguments?.Invoke(args) ?? args;
            commandHandler.BeforeRestart?.Invoke();
            var id = sessionData.SessionId;
            bool saved = id != null && File.Exists(sessionData.History.PathOf(id));
            Environment.ExitCode = Restart.Run(restartArgs, saved ? id : null, sessionData.WorkspaceRoot);
        }
        else
        {
            commandHandler.AfterExit?.Invoke();
        }
    }
}
