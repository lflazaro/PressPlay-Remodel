using System.Globalization;
using System.Text;

namespace PressPlay.Models;

/// <summary>What a column of an outline holds.</summary>
public enum OutlineField { Number, Kind, Title, Planned, Actual, Start, Pictures, Graphics, OutWords, Speaker, Notes, Status, Script }

/// <summary>
/// Outlines as tables of text, to take them to a spreadsheet and to bring in those that a newsroom already has. The
/// columns can come in any order; they are recognised by their headings, in English or in Spanish.
/// </summary>
public static class RundownSheet
{
    private static readonly (OutlineField Field, string[] Names)[] Headings =
    {
        (OutlineField.Number, new[] { "no", "n", "nº", "num", "number", "numero", "pos", "orden", "order", "#" }),
        (OutlineField.Kind, new[] { "type", "tipo", "format", "formato", "kind", "not" }),
        (OutlineField.Title, new[] { "title", "titulo", "noticia", "noticia titulo", "slug", "item", "story", "contenido", "content", "tema", "descripcion", "description", "asunto" }),
        (OutlineField.Planned, new[] { "planned", "duracion", "dura", "dur", "duration", "length", "lasts", "tiempo", "time", "trt", "est", "estimated", "previsto" }),
        (OutlineField.Actual, new[] { "actual", "on the timeline", "real" }),
        (OutlineField.Start, new[] { "start", "starts", "starts at", "hora", "inicio", "t inicio", "clock", "at", "fin", "end" }),
        (OutlineField.Pictures, new[] { "pictures", "video", "video id", "imagen", "imagenes", "images", "origen", "source", "shots", "planos", "visual" }),
        (OutlineField.Graphics, new[] { "graphics", "graphic", "grafico", "graficos", "rot", "rotulo", "rotulos", "gfx", "supers", "cg" }),
        (OutlineField.OutWords, new[] { "out words", "outwords", "out", "out cue", "outcue", "last words", "cola", "pie", "cola pie" }),
        (OutlineField.Speaker, new[] { "who", "who speaks", "speaker", "quien", "loc", "locutor", "presenter", "presentador", "reporter", "redactor", "talent" }),
        (OutlineField.Notes, new[] { "notes", "notas", "observaciones", "comments", "comentarios", "remarks", "d a" }),
        (OutlineField.Status, new[] { "status", "estado", "st", "video st" }),
        (OutlineField.Script, new[] { "script", "text", "texto", "guion", "off", "locucion" })
    };

    public static string NameOf(OutlineField field) => field switch
    {
        OutlineField.Number => "No.", OutlineField.Kind => "Type", OutlineField.Pictures => "Video", OutlineField.OutWords => "Out words", OutlineField.Speaker => "Who", _ => field.ToString()
    };

    // ── Reading ─────────────────────────────────────────────────────────────

    /// <summary>Cells of a text copied from a spreadsheet: tabs between cells, and quotes around those with several lines.</summary>
    public static List<string[]> CellsOf(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool isQuoted = false;
        void EndCell()
        {
            row.Add(cell.ToString().Trim());
            cell.Clear();
        }
        void EndRow()
        {
            EndCell();
            if (row.Any(c => c.Length > 0)) rows.Add(row.ToArray());
            row.Clear();
        }
        text = text.ReplaceLineEndings("\n");
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (isQuoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') cell.Append(text[++i]);
                else isQuoted = false;
            }
            else if (c == '"' && cell.Length == 0 && ClosesACell(text, i)) isQuoted = true;
            else if (c == '\t') EndCell();
            else if (c == '\n') EndRow();
            else cell.Append(c);
        }
        EndRow();
        return rows;
    }

    /// <summary>A quotation that merely begins with a quote mark isn't a quoted cell.</summary>
    private static bool ClosesACell(string text, int from)
    {
        for (int i = from + 1; i < text.Length; i++)
        {
            if (text[i] != '"')
                continue;
            if (i + 1 < text.Length && text[i + 1] == '"') i++;
            else return i + 1 >= text.Length || text[i + 1] is '\t' or '\n';
        }
        return false;
    }

    /// <summary>The texts of a sheet that keeps them apart from the outline, by the number of the row they belong to.</summary>
    public static Dictionary<string, string> ScriptsOf(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var (columns, first) = ColumnsOf(rows);
        var scripts = new Dictionary<string, string>();
        if (first == 0 || columns.FirstOrDefault(c => c.Field == OutlineField.Script) is not (OutlineField.Script, var text) || columns.All(c => c.Field != OutlineField.Number))
            return scripts;
        int number = columns.First(c => c.Field == OutlineField.Number).At;
        foreach (var cells in rows.Skip(first).Where(c => Math.Max(number, text) < c.Count && c[number].Trim().Length > 0 && c[text].Trim().Length > 0))
            scripts.TryAdd(cells[number].Trim(), cells[text].Trim());
        return scripts;
    }

    /// <summary>The rows of a table. Totals and headings of the spreadsheet itself are left out.</summary>
    /// <param name="scripts">Texts that are on another sheet.</param>
    public static List<RundownSegment> Read(IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyDictionary<string, string>? scripts = null)
    {
        var parts = new List<RundownSegment>();
        var (columns, first) = ColumnsOf(rows);
        foreach (var cells in rows.Skip(first))
        {
            string Of(OutlineField field) => string.Join(", ", columns.Where(c => c.Field == field && c.At < cells.Count).Select(c => cells[c.At].Trim()).Where(t => t.Length > 0).Distinct());
            var filled = cells.Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
            if (filled.Count == 0)
                continue;
            if (filled.Select(RundownText.BlockOf).FirstOrDefault(n => n is not null) is { } name)
            {
                // The name can be in the same cell or in the one for titles.
                var title = Of(OutlineField.Title);
                parts.Add(new RundownSegment { Kind = SegmentKind.Block, Title = name.Length > 0 || RundownText.BlockOf(title) is not null ? name : title });
                continue;
            }
            if (IsTotal(filled))
                continue;
            var mark = Of(OutlineField.Kind);
            var part = new RundownSegment
            {
                Title = Of(OutlineField.Title), Speaker = Of(OutlineField.Speaker), Script = Of(OutlineField.Script), Pictures = Of(OutlineField.Pictures), Graphics = Of(OutlineField.Graphics),
                OutWords = Of(OutlineField.OutWords), Notes = Of(OutlineField.Notes), Status = StatusOf(Of(OutlineField.Status)), IsFloated = Plain(Of(OutlineField.Status)) == "floated"
            };
            if (part.Script.Length == 0 && scripts is not null && scripts.TryGetValue(Of(OutlineField.Number), out var script)) part.Script = script;
            var kind = RundownText.KindOf(mark);
            part.Kind = kind ?? (part.Script.Length > 0 ? SegmentKind.VoiceOver : SegmentKind.Tape);
            if (kind is null && mark.Length > 0) part.Notes = part.Notes.Length > 0 ? $"{mark}. {part.Notes}" : mark;
            if (TimeCode.TryParseLength(Of(OutlineField.Planned), out double seconds)) part.PlannedSeconds = seconds;
            if (part.Title.Length == 0 && part.Script.Length == 0 && part.Notes.Length == 0 && part.Pictures.Length == 0 && kind is null)
                continue;
            // What was worked out from the text when it was copied isn't written by anybody.
            if (part.Script.Length > 0 && RundownFacts.OutWordsOf(new RundownSegment { Script = part.Script }) == part.OutWords) part.OutWords = "";
            parts.Add(part);
        }
        return parts;
    }

    /// <summary>It says what each column is, as outlines do.</summary>
    public static bool HasHeadings(IReadOnlyList<IReadOnlyList<string>> rows) => ColumnsOf(rows).First > 0;

    private static (List<(OutlineField Field, int At)> Columns, int First) ColumnsOf(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        for (int r = 0; r < Math.Min(rows.Count, 15); r++)
        {
            var found = new List<(OutlineField Field, int At)>();
            for (int i = 0; i < rows[r].Count; i++)
                if (Plain(rows[r][i]) is { Length: > 0 } name && Headings.FirstOrDefault(h => h.Names.Contains(name)) is { Names: not null } heading)
                    found.Add((heading.Field, i));
            if (found.Count >= 2 && found.Any(f => f.Field is OutlineField.Title or OutlineField.Kind or OutlineField.Script))
                // Two columns of times: the first is the one that was planned.
                return (found.Where((f, i) => f.Field != OutlineField.Planned || found.FindIndex(o => o.Field == OutlineField.Planned) == i).ToList(), r + 1);
        }
        return (Guess(rows), 0);
    }

    /// <summary>Without headings: the column of marks, the one of times, the one with most to say, and the rest as notes.</summary>
    private static List<(OutlineField Field, int At)> Guess(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        int width = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        var texts = Enumerable.Range(0, width).Select(i => rows.Where(r => i < r.Count && r[i].Trim().Length > 0).Select(r => r[i].Trim()).ToList()).ToList();
        double Share(int i, Func<string, bool> test) => texts[i].Count == 0 ? 0 : (double)texts[i].Count(test) / texts[i].Count;
        var free = Enumerable.Range(0, width).Where(i => texts[i].Count > 0).ToList();
        var columns = new List<(OutlineField Field, int At)>();
        void Take(OutlineField field, Func<int, double> score, double least)
        {
            if (free.Count == 0 || score(free.MaxBy(score)) is var best && best < least)
                return;
            int at = free.MaxBy(score);
            columns.Add((field, at));
            free.Remove(at);
        }
        Take(OutlineField.Kind, i => Share(i, t => RundownText.KindOf(t) is not null), 0.5);
        Take(OutlineField.Planned, i => Share(i, t => t.Contains(':') && TimeCode.TryParseLength(t, out _)), 0.5);
        free.RemoveAll(i => Share(i, t => t.Any(char.IsLetter)) < 0.3);
        Take(OutlineField.Title, i => texts[i].Count * 100 + Math.Min(60, texts[i].Average(t => t.Length)), 1);
        columns.AddRange(free.Select(i => (OutlineField.Notes, i)));
        return columns;
    }

    private static bool IsTotal(List<string> cells) =>
        cells.Any(c => Plain(c) is var t && (t.StartsWith("total") || t.StartsWith("subtotal") || t.StartsWith("duracion") || t.StartsWith("duration"))) && cells.All(c => c.Length < 30) && cells.Count <= 4;

    private static SegmentStatus StatusOf(string text) => Plain(text) switch
    {
        "recorded" or "grabado" => SegmentStatus.Recorded,
        "edited" or "editado" or "montado" => SegmentStatus.Edited,
        "approved" or "done" or "ok" or "aprobado" or "visto bueno" => SegmentStatus.Approved,
        _ => SegmentStatus.ToDo
    };

    /// <summary>In small letters, without accents or signs.</summary>
    private static string Plain(string text)
    {
        var plain = new StringBuilder();
        foreach (char c in text.Normalize(NormalizationForm.FormD).ToLowerInvariant())
            if (char.IsLetterOrDigit(c) || c is 'º' or '#') plain.Append(c);
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && plain.Length > 0 && plain[^1] != ' ') plain.Append(' ');
        return plain.ToString().Trim();
    }

    // ── Writing ─────────────────────────────────────────────────────────────

    /// <summary>What a cell of the outline says.</summary>
    public static string TextOf(Project project, RundownLine line, OutlineField field) => field switch
    {
        OutlineField.Number => line.Part.IsBlock ? "" : line.Number.ToString(),
        OutlineField.Kind => line.Part.IsBlock ? $"BLOCK {line.Number}" : RundownNames.CodeOf(line.Part.Kind),
        OutlineField.Title => line.Part.Title,
        OutlineField.Planned => line.Planned > 0 ? TimeCode.FormatShort(line.Planned) : "",
        OutlineField.Actual => line.Placed > 0 ? TimeCode.FormatShort(line.Placed) : "",
        OutlineField.Start => line.IsCounted || line.Part.IsBlock ? TimeCode.FormatShort(line.Start) : "",
        _ when line.Part.IsBlock => field == OutlineField.Notes ? line.Part.Notes : "",
        OutlineField.Pictures => RundownFacts.PicturesOf(project, line.Part),
        OutlineField.Graphics => RundownFacts.GraphicsOf(project, line.Part),
        OutlineField.OutWords => RundownFacts.OutWordsOf(line.Part),
        OutlineField.Speaker => RundownFacts.SpeakerOf(project, line.Part),
        OutlineField.Notes => line.Part.Notes,
        OutlineField.Status => RundownNames.NameOf(line.Part.Status),
        _ => line.Part.Script
    };

    /// <summary>Rows as a spreadsheet understands them when they are pasted.</summary>
    public static string Write(Project project, IEnumerable<RundownLine> lines, bool withHeadings = true)
    {
        var fields = Enum.GetValues<OutlineField>();
        var text = new StringBuilder();
        if (withHeadings) text.AppendJoin('\t', fields.Select(NameOf)).Append("\r\n");
        foreach (var line in lines)
            text.AppendJoin('\t', fields.Select(f => Quoted(TextOf(project, line, f)))).Append("\r\n");
        return text.ToString();
    }

    private static string Quoted(string cell) => cell.IndexOfAny(new[] { '\t', '\n', '\r', '"' }) < 0 ? cell : $"\"{cell.ReplaceLineEndings("\n").Replace("\"", "\"\"")}\"";
}
