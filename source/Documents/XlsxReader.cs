using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SolventiusHarness.Documents;

public sealed class XlsxReader : IDocumentReader
{
    public const int MaxRows = 2000;
    public const int MaxColumns = 16384;
    public const int MaxWorkbookChars = 8 * 1024 * 1024;

    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly Regex FormatNoise = new("\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.|_.|\\*.");

    public bool CanRead(string extension) => extension is ".xlsx" or ".xlsm";

    public (string? Text, string? Error) Read(string path)
    {
        if (!ZipXml.IsZip(path))
        {
            return (null, ZipXml.NotValid(path, "Excel"));
        }

        using var zip = ZipFile.OpenRead(path);
        var workbook = ZipXml.Load(zip, "xl/workbook.xml")?.Root;
        if (workbook is null)
        {
            return (null, ZipXml.NotValid(path, "Excel"));
        }

        var targets = new Dictionary<string, string>();
        foreach (var rel in ZipXml.Load(zip, "xl/_rels/workbook.xml.rels")?.Root?.Elements(Rel + "Relationship") ?? [])
        {
            var id = (string?)rel.Attribute("Id");
            if (!string.IsNullOrEmpty(id))
            {
                targets.TryAdd(id, (string?)rel.Attribute("Target") ?? "");
            }
        }
        var strings = SharedStrings(zip);
        var dateStyles = DateStyles(zip);
        bool date1904 = (string?)workbook.Element(S + "workbookPr")?.Attribute("date1904") is "1" or "true";

        var lines = new List<string>();
        long chars = 0;
        foreach (var sheet in workbook.Element(S + "sheets")?.Elements(S + "sheet") ?? [])
        {
            string header = $"--- sheet: {(string?)sheet.Attribute("name")} ---";
            if (chars + header.Length > MaxWorkbookChars)
            {
                lines.Add("[workbook is too large; remaining sheets omitted]");
                break;
            }
            lines.Add(header);
            chars += header.Length;
            if (!targets.TryGetValue((string?)sheet.Attribute(R + "id") ?? "", out var target))
            {
                continue;
            }
            var entry = ResolveTarget(target);
            var data = entry is null ? null : ZipXml.Load(zip, entry)?.Root?.Element(S + "sheetData");
            if (!AddRows(data, strings, dateStyles, date1904, lines, ref chars))
            {
                break;
            }
        }
        return (string.Join("\n", lines), null);
    }

    private static string? ResolveTarget(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }
        string normalized = target.Replace('\\', '/');
        string combined = normalized.StartsWith('/') ? normalized[1..] : "xl/" + normalized;
        var parts = new List<string>();
        foreach (var segment in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }
            if (segment == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }
                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(segment);
            }
        }
        return parts.Count > 0 ? string.Join("/", parts) : null;
    }

    private static bool AddRows(XElement? data, List<string> strings, HashSet<int> dateStyles, bool date1904, List<string> lines, ref long chars)
    {
        int count = 0;
        foreach (var row in data?.Elements(S + "row") ?? [])
        {
            var cells = new List<string>();
            foreach (var cell in row.Elements(S + "c"))
            {
                int column = Column((string?)cell.Attribute("r")) ?? cells.Count;
                string value = CellText(cell, strings, dateStyles, date1904);
                if (column < cells.Count)
                {
                    cells[column] = value;
                }
                else
                {
                    while (cells.Count < column)
                    {
                        cells.Add("");
                    }
                    cells.Add(value);
                }
            }
            while (cells.Count > 0 && cells[^1].Length == 0)
            {
                cells.RemoveAt(cells.Count - 1);
            }
            if (cells.Count == 0)
            {
                continue;
            }
            if (count == MaxRows)
            {
                lines.Add($"[sheet has more rows; showing the first {MaxRows}]");
                return true;
            }
            string line = string.Join("\t", cells);
            if (chars + line.Length > MaxWorkbookChars)
            {
                lines.Add($"[workbook is too large; showing the first {count} rows of this sheet]");
                return false;
            }
            lines.Add(line);
            chars += line.Length;
            count++;
        }
        return true;
    }

    private static string CellText(XElement cell, List<string> strings, HashSet<int> dateStyles, bool date1904)
    {
        var value = (string?)cell.Element(S + "v");
        switch ((string?)cell.Attribute("t"))
        {
            case "s":
                return int.TryParse(value, out int index) && index >= 0 && index < strings.Count ? strings[index] : "";
            case "inlineStr":
                return Text(cell.Element(S + "is"));
            case "b":
                return value == "1" ? "TRUE" : "FALSE";
            case "str":
            case "e":
                return value ?? "";
        }

        if (value is null)
        {
            return "";
        }
        if (int.TryParse((string?)cell.Attribute("s"), out int style) && dateStyles.Contains(style)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double serial))
        {
            return DateText(serial, date1904) ?? value;
        }
        return value;
    }

    private static string? DateText(double serial, bool date1904)
    {
        if (!double.IsFinite(serial))
        {
            return null;
        }
        if (date1904)
        {
            serial += 1462;
        }
        if (serial < 0 || serial > 2958465)
        {
            return null;
        }
        if (serial < 1)
        {
            return DateTime.FromOADate(serial + 1).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }
        var date = DateTime.FromOADate(serial);
        return date.ToString(date.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    private static List<string> SharedStrings(ZipArchive zip)
    {
        var root = ZipXml.Load(zip, "xl/sharedStrings.xml")?.Root;
        return root?.Elements(S + "si").Select(Text).ToList() ?? [];
    }

    private static string Text(XElement? element)
    {
        if (element is null)
        {
            return "";
        }
        return string.Concat(element.Descendants(S + "t").Where(t => t.Parent?.Name != S + "rPh").Select(t => t.Value));
    }

    private static HashSet<int> DateStyles(ZipArchive zip)
    {
        var root = ZipXml.Load(zip, "xl/styles.xml")?.Root;
        if (root is null)
        {
            return [];
        }

        var custom = new HashSet<int>();
        foreach (var f in root.Element(S + "numFmts")?.Elements(S + "numFmt") ?? [])
        {
            if (IsDateFormat((string?)f.Attribute("formatCode") ?? "") && int.TryParse((string?)f.Attribute("numFmtId"), out int fmtId))
            {
                custom.Add(fmtId);
            }
        }
        var styles = new HashSet<int>();
        int index = 0;
        foreach (var xf in root.Element(S + "cellXfs")?.Elements(S + "xf") ?? [])
        {
            int id = int.TryParse((string?)xf.Attribute("numFmtId"), out int parsed) ? parsed : 0;
            if (id is >= 14 and <= 22 or >= 45 and <= 47 || custom.Contains(id))
            {
                styles.Add(index);
            }
            index++;
        }
        return styles;
    }

    public static bool IsDateFormat(string formatCode)
    {
        var code = FormatNoise.Replace(formatCode, "").ToLowerInvariant();
        return code.IndexOfAny(['d', 'm', 'y', 'h', 's']) >= 0;
    }

    private static int? Column(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return null;
        }
        int column = 0;
        foreach (char raw in reference)
        {
            char c = char.ToUpperInvariant(raw);
            if (c is < 'A' or > 'Z')
            {
                break;
            }
            column = column * 26 + (c - 'A' + 1);
            if (column > MaxColumns)
            {
                return null;
            }
        }
        return column > 0 ? column - 1 : null;
    }
}
