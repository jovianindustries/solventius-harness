using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace SolventiusHarness.Documents;

public sealed class OdfReader : IDocumentReader
{
    public const int MaxRepeat = 1000;
    public const int MaxSheetChars = 8 * 1024 * 1024;

    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";

    public bool CanRead(string extension) => extension is ".odt" or ".ods";

    public (string? Text, string? Error) Read(string path)
    {
        if (!ZipXml.IsZip(path))
        {
            return (null, ZipXml.NotValid(path, "OpenDocument"));
        }

        using var zip = ZipFile.OpenRead(path);
        var body = ZipXml.Load(zip, "content.xml")?.Root?.Element(Office + "body");
        var lines = new List<string>();
        if (body?.Element(Office + "text") is { } text)
        {
            long chars = 0;
            AddBlocks(text, lines, ref chars);
        }
        else if (body?.Element(Office + "spreadsheet") is { } spreadsheet)
        {
            foreach (var sheet in spreadsheet.Elements(Table + "table"))
            {
                lines.Add($"--- sheet: {(string?)sheet.Attribute(Table + "name")} ---");
                AddSheetRows(sheet, lines);
            }
        }
        else
        {
            return (null, ZipXml.NotValid(path, "OpenDocument text or spreadsheet"));
        }
        return (string.Join("\n", lines), null);
    }

    private static bool AddBlocks(XElement parent, List<string> lines, ref long chars)
    {
        foreach (var element in parent.Elements())
        {
            if (element.Name == Text + "p" || element.Name == Text + "h")
            {
                if (!AppendLine(lines, ParagraphText(element), ref chars))
                {
                    return false;
                }
            }
            else if (element.Name == Table + "table")
            {
                foreach (var row in element.Descendants(Table + "table-row"))
                {
                    if (!AppendLine(lines, string.Join(" | ", row.Elements(Table + "table-cell").Select(CellText)), ref chars))
                    {
                        return false;
                    }
                }
            }
            else if (!AddBlocks(element, lines, ref chars))
            {
                return false;
            }
        }
        return true;
    }

    private static bool AppendLine(List<string> lines, string line, ref long chars)
    {
        if (chars + line.Length > MaxSheetChars)
        {
            lines.Add("[document is too large; remaining content omitted]");
            return false;
        }
        lines.Add(line);
        chars += line.Length;
        return true;
    }

    private static void AddSheetRows(XElement sheet, List<string> lines)
    {
        int count = 0;
        long chars = 0;
        foreach (var row in sheet.Descendants(Table + "table-row"))
        {
            var cells = new List<string>();
            int empty = 0;
            foreach (var cell in row.Elements().Where(e => e.Name == Table + "table-cell" || e.Name == Table + "covered-table-cell"))
            {
                var text = CellText(cell);
                int repeat = Repeat(cell, "number-columns-repeated");
                if (text.Length == 0)
                {
                    empty = Math.Min(MaxRepeat, empty + repeat);
                    continue;
                }
                cells.AddRange(Enumerable.Repeat("", Math.Min(Math.Min(empty, MaxRepeat), XlsxReader.MaxColumns - cells.Count)));
                cells.AddRange(Enumerable.Repeat(text, Math.Min(Math.Min(repeat, MaxRepeat), XlsxReader.MaxColumns - cells.Count)));
                empty = 0;
                if (cells.Count >= XlsxReader.MaxColumns)
                {
                    break;
                }
            }
            if (cells.Count == 0)
            {
                continue;
            }

            var line = string.Join("\t", cells);
            for (int i = Math.Min(Repeat(row, "number-rows-repeated"), MaxRepeat); i > 0; i--)
            {
                if (count == XlsxReader.MaxRows)
                {
                    lines.Add($"[sheet has more rows; showing the first {XlsxReader.MaxRows}]");
                    return;
                }
                if (chars + line.Length > MaxSheetChars)
                {
                    lines.Add($"[sheet is too large; showing the first {count} rows]");
                    return;
                }
                lines.Add(line);
                chars += line.Length;
                count++;
            }
        }
    }

    private static int Repeat(XElement element, string attribute) =>
        int.TryParse((string?)element.Attribute(Table + attribute), out int n) && n > 1 ? Math.Min(n, MaxRepeat) : 1;

    private static string CellText(XElement cell)
    {
        var text = string.Join(" ", cell.Elements(Text + "p").Select(ParagraphText)).Trim();
        if (text.Length > 0)
        {
            return text;
        }
        return (string?)cell.Attribute(Office + "value") ?? (string?)cell.Attribute(Office + "date-value")
            ?? (string?)cell.Attribute(Office + "boolean-value") ?? "";
    }

    private static string ParagraphText(XElement paragraph)
    {
        var text = new StringBuilder();
        AppendText(paragraph, text);
        return text.ToString();
    }

    private static void AppendText(XElement element, StringBuilder text)
    {
        foreach (var node in element.Nodes())
        {
            if (node is XText plain)
            {
                text.Append(plain.Value);
            }
            else if (node is XElement child)
            {
                if (child.Name == Text + "s")
                {
                    text.Append(' ', int.TryParse((string?)child.Attribute(Text + "c"), out int n) && n > 1 ? Math.Min(n, MaxRepeat) : 1);
                }
                else if (child.Name == Text + "tab")
                {
                    text.Append('\t');
                }
                else if (child.Name == Text + "line-break")
                {
                    text.Append('\n');
                }
                else if (child.Name != Office + "annotation" && child.Name != Text + "note")
                {
                    AppendText(child, text);
                }
            }
        }
    }
}
