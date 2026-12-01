namespace SolventiusHarness.UI;

public record Report(string Text, IReadOnlyList<ReportBlock> Blocks);

public abstract record ReportBlock;

public record ReportNote(string Text) : ReportBlock;

public record ReportTable(string? Title, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<int> RightColumns, bool CodeFirstColumn = false) : ReportBlock;

public record ReportItems(string? Title, IReadOnlyList<ReportItem> Items) : ReportBlock;

public record ReportItem(string Name, string Text, string? Badge = null);
