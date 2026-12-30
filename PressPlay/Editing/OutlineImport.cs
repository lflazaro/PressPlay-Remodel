using System.IO;
using System.Text;
using ClosedXML.Excel;
using PressPlay.Models;

namespace PressPlay.Editing;

/// <summary>Outlines that already exist in a spreadsheet or in a text file.</summary>
public static class OutlineImport
{
    public const string Filter = "Outlines and scripts (*.xlsx, *.csv, *.txt)|*.xlsx;*.xlsm;*.csv;*.tsv;*.txt|All files|*.*";

    /// <summary>The rows of a file; empty if there is nothing in it that looks like an outline.</summary>
    public static List<RundownSegment> Read(string file)
    {
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".xlsx" or ".xlsm": return ReadBook(file);
            case ".csv" or ".tsv":
                var text = File.ReadAllText(file, EncodingOf(file));
                return RundownSheet.Read(RundownSheet.CellsOf(Tabbed(text)));
            default:
                text = File.ReadAllText(file, EncodingOf(file));
                return text.Contains('\t') ? RundownSheet.Read(RundownSheet.CellsOf(text)) : RundownText.Parse(text);
        }
    }

    private static List<RundownSegment> ReadBook(string file)
    {
        // It may be open in Excel at the same time.
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var book = new XLWorkbook(stream);
        var sheets = book.Worksheets.Where(s => s.Visibility == XLWorksheetVisibility.Visible).Take(12).Select(s => s.RangeUsed()).OfType<IXLRange>()
            .Select(used => used.Rows().Take(2000).Where(r => !r.WorksheetRow().IsHidden).Select(r => (IReadOnlyList<string>)r.Cells().Take(60).Select(TextOf).ToArray()).ToList()).ToList();
        var read = sheets.Select(rows => (IsOutline: RundownSheet.HasHeadings(rows), Parts: RundownSheet.Read(rows, sheets.Where(s => s != rows).Select(RundownSheet.ScriptsOf).FirstOrDefault(s => s.Count > 0)))).Where(s => s.Parts.Count > 0).ToList();
        // Many books begin with a cover. Without headings anywhere, the sheet with most in it.
        return read.Count == 0 ? new() : read.FirstOrDefault(s => s.IsOutline).Parts ?? read.MaxBy(s => s.Parts.Count).Parts;
    }

    private static string TextOf(IXLCell cell)
    {
        try
        {
            // Times are fractions of a day for a spreadsheet, whatever they look like.
            if (cell.DataType == XLDataType.TimeSpan) return Clock(cell.GetTimeSpan().TotalSeconds);
            if (cell.DataType == XLDataType.DateTime && cell.GetDateTime() is var date && date.Year <= 1900) return Clock(date.TimeOfDay.TotalSeconds);
            if (cell.DataType == XLDataType.Number && cell.Style.NumberFormat.Format.Contains(":mm", StringComparison.OrdinalIgnoreCase)) return Clock(cell.GetDouble() * 86400);
            return cell.GetFormattedString().Trim();
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or NotImplementedException)
        {
            return "";
        }
    }

    private static string Clock(double seconds) => $"{(int)seconds / 3600}:{(int)seconds / 60 % 60:00}:{(int)seconds % 60:00}";

    /// <summary>UTF-8 if it can be; otherwise what Excel writes in this country.</summary>
    private static Encoding EncodingOf(string file)
    {
        try
        {
            new UTF8Encoding(false, true).GetString(File.ReadAllBytes(file));
            return Encoding.UTF8;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1;
        }
    }

    /// <summary>With tabs instead of commas or semicolons, which change from one country to another.</summary>
    private static string Tabbed(string text)
    {
        var first = text.Split('\n').Take(12).ToList();
        char mark = new[] { '\t', ';', ',' }.MaxBy(m => first.Sum(l => l.Count(c => c == m)) * (m == '\t' ? 3 : 1));
        if (mark == '\t')
            return text;
        var tabbed = new StringBuilder(text.Length);
        bool isQuoted = false;
        foreach (char c in text)
        {
            if (c == '"') isQuoted = !isQuoted;
            tabbed.Append(c == mark && !isQuoted ? '\t' : c);
        }
        return tabbed.ToString();
    }
}
