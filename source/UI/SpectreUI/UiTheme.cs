using Spectre.Console;

namespace SolventiusHarness.UI
{
    public static class UiTheme
    {
        public static readonly BoxBorder PanelBorder = BoxBorder.Rounded;
        public static readonly Color ReasoningBorder = Color.Grey;
        public static readonly Color ToolCallBorder = Color.BlueViolet;
        public static readonly Color ToolResultBorder = Color.Grey;
        public static readonly Color CodePanelBorder = Color.Grey;

        public static readonly string AssistantLabel = "#b4b4b4";
        public static readonly string ReasoningHeader = "grey";
        public static readonly string ToolCallHeader = "blue";
        public static readonly string ToolResultHeader = "grey";
        public static readonly string CodePanelHeader = "grey";
        public static readonly string Prompt = "green";
        public static readonly string InputRule = "#3e4451";
        public static readonly string Confirm = "#ff3c00";
        public static readonly string ConfirmWrite = "yellow";
        public static readonly string ConfirmReadOnly = "grey";
        public static readonly string Question = "#61afef";

        public static readonly string ModeManual = "green";
        public static readonly string ModePlan = "#61afef";
        public static readonly string ModeEdit = "yellow";
        public static readonly string ModeAuto = "#ff8700";
        public static readonly string ModeFull = "red";
        public static readonly string ModeRestricted = "#5fafaf";

        public static readonly string Spinner = "#61afef";
        public static readonly string MenuSelected = "#61afef";
        public static readonly string MenuItem = "#d0d0d0";
        public static readonly string MenuHint = "grey";
        public static readonly string Queued = "grey";
        public static readonly string Btw = "#c3a6e8";
        public static readonly int BtwMaxRows = 16;
        public static readonly string Hint = "#7fa7c9";
        public static readonly int MenuMaxRows = 8;
        public static readonly int ActivityMaxRows = 6;
        public static readonly int LiveReplyRows = 6;
        public static readonly string ToolRunning = "#61afef";
        public static readonly int AgentMaxRows = 4;
        public static readonly int AgentTaskMaxChars = 48;
        public static readonly string AgentRunning = "#61afef";
        public static readonly string AgentQueued = "grey";
        public static readonly string AgentWaiting = "yellow";
        public static readonly string ReasoningProgress = "grey";
        public static readonly int SpinnerDelayMs = 300;
        public static readonly int ResizeSettleMs = 150;
        public static readonly int ReplayMaxBlocks = 200;
        public static readonly string ToolOk = "grey";
        public static readonly string ToolFailed = "red";
        public static readonly string ToolRefused = "yellow";
        public static readonly int ToolSummaryMaxChars = 100;
        public static readonly string Thought = "grey";
        public static readonly string HeaderBorder = "#3e4451";
        public static readonly string HeaderLabel = "grey";
        public static readonly string HeaderTitle = "#61afef";
        public static readonly string WorkspaceLabel = "#7fa7c9";
        public static readonly string BranchLabel = "grey";

        public static readonly string SystemMessage = "#7fa7c9";
        public static readonly Color ReportBorder = Color.Grey35;
        public static readonly string ReportHeader = "#7fa7c9 bold";
        public static readonly string ReportBadge = "green";
        public static readonly string WarningLabel = "yellow";
        public static readonly string ErrorLabel = "red";
        public static readonly string StatsLine = "grey";
        public static readonly int ContextWarnPercent = 70;
        public static readonly int ContextFullPercent = 90;
        public static readonly int CacheLowPercent = 50;
        public static readonly int ContextBarCells = 10;
        public static readonly char ContextBarFull = '▰';
        public static readonly char ContextBarEmpty = '▱';

        public static readonly string H1Underline = "grey";
        public static readonly string H3Heading = "grey";
        public static readonly string ListMarker = "green";
        public static readonly string Quote = "grey";
        public static readonly string InlineCode = "#56b6c2";
        public static readonly string Link = "#61afef";
        public static readonly string Rule = "grey";

        public static readonly string DiffAdded = "green";
        public static readonly string DiffRemoved = "red";
        public static readonly string DiffHunk = "#56b6c2";
        public static readonly string DiffHeader = "grey bold";
        public static readonly int DiffContextLines = 1;
        public static readonly string DiffAddedBackground = "#16301c";
        public static readonly string DiffAddedEmphasis = "#245c34";
        public static readonly string DiffRemovedBackground = "#3a1a1d";
        public static readonly string DiffRemovedEmphasis = "#6e252c";
        public static readonly string LineNumber = "#5c6370";

        public static readonly string SyntaxKeyword = "#c678dd";
        public static readonly string SyntaxString = "#98c379";
        public static readonly string SyntaxComment = "#7f848e italic";
        public static readonly string SyntaxNumber = "#d19a66";
        public static readonly string SyntaxType = "#e5c07b";

        public static readonly string ToolBullet = "#61afef";
        public static readonly string ToolArgs = "grey";
        public static readonly string ToolMainArg = "#d0d0d0";
        public static readonly int ToolResultMaxLines = 12;
        public static readonly int CreatePreviewLines = 60;
        public static readonly int EditPreviewLines = 120;
        public static readonly int DiffMaxPadWidth = 120;

        public static readonly string ConsoleBackground = "#131313";
        public static readonly string ConsoleForeground = "#b4b4b4";
        public static readonly string UserInput = "\e[97m";
        public static readonly string UserText = "white";
        public static readonly char H1UnderlineChar = '━';
        public static readonly int H1UnderlineWidth = 40;
        public static readonly char RuleChar = '─';
        public static readonly int RuleWidth = 40;

        public static string ModeColor(Core.SessionMode mode)
        {
            return mode switch
            {
                Core.SessionMode.Plan => ModePlan,
                Core.SessionMode.Edit => ModeEdit,
                Core.SessionMode.Auto => ModeAuto,
                Core.SessionMode.Full => ModeFull,
                Core.SessionMode.Restricted => ModeRestricted,
                _ => ModeManual
            };
        }
    }
}
