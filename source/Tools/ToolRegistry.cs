namespace SolventiusHarness.Tools;

public static class ToolRegistry
{
    public static List<ITool> All()
    {
        return
        [
            new ReadFile(),
            new ListDirectory(),
            new Grep(),
            new Glob(),
            new WebSearch(),
            new WebFetch(),
            new AskUserQuestion(),
            new ReportFindings(),
            new EnterPlanMode(),
            new ExitPlanMode(),
            new ScheduleWakeup(),
            new Cron(),
            new SpawnAgent(),
            new UseSkill(),
            new ToolSearch(),
            new Memory(),
            new EditFile(),
            new CreateFile(),
            new DeleteFileOrFolder(),
            new GenerateImage(),
            new RunShell()
        ];
    }
}
