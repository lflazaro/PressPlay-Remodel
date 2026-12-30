using ClosedXML.Excel;
using PressPlay.Models;

namespace PressPlay.Export;

public static partial class OutlineExport
{
    /// <summary>With hours, minutes and seconds: a spreadsheet takes 1:30 for an hour and a half.</summary>
    private const string Length = "[h]:mm:ss";

    /// <param name="withClock">Times of the day, if the story has an air time, instead of times from zero.</param>
    public static void ToExcel(Project project, string file, bool withClock = true)
    {
        using var book = new XLWorkbook();
        (book.Properties.Title, book.Properties.Author) = ($"{TitleOf(project)} - Step outline", project.Story.Reporter);
        book.CalculateMode = XLCalculateMode.Auto;
        var times = RundownTimes.Of(project);
        AddOutline(book, project, times, ClockOf(project, withClock));
        AddScript(book, project, times);
        AddGraphics(book, project);
        AddSources(book, project);
        // The results go in the file too, for what shows it without working it out, such as a phone.
        book.SaveAs(file, new SaveOptions { EvaluateFormulasBeforeSaving = true });
    }

    private static IXLWorksheet AddSheet(XLWorkbook book, string name)
    {
        var sheet = book.Worksheets.Add(name);
        sheet.Style.Font.SetFontName("Segoe UI").Font.SetFontSize(10).Font.SetFontColor(XLColor.FromHtml(Ink)).Alignment.SetVertical(XLAlignmentVerticalValues.Center);
        sheet.ShowGridLines = false;
        return sheet;
    }

    private static void Fill(IXLRangeBase range, string color) => range.Style.Fill.SetBackgroundColor(XLColor.FromHtml(color));

    private static void AddTitle(IXLWorksheet sheet, string name, Project project, int columns)
    {
        var band = sheet.Range(1, 1, 1, columns).Merge();
        band.FirstCell().Value = $"{name.ToUpper()}  ·  {TitleOf(project)}";
        band.Style.Font.SetBold().Font.SetFontSize(15).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        Fill(band, Band);
        sheet.Row(1).Height = 30;
    }

    private static void AddHeadings(IXLWorksheet sheet, int row, params string[] names)
    {
        for (int i = 0; i < names.Length; i++)
            sheet.Cell(row, i + 1).Value = names[i].ToUpper();
        var range = sheet.Range(row, 1, row, names.Length);
        range.Style.Font.SetBold().Font.SetFontSize(9).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        Fill(range, Heading);
        sheet.Row(row).Height = 20;
    }

    private static void Time(IXLCell cell, double seconds, string format = Length)
    {
        // Days, which is how a spreadsheet counts time, so it can be added up.
        cell.Value = Math.Round(seconds) / 86400;
        cell.Style.NumberFormat.Format = format;
    }

    // ── The outline ─────────────────────────────────────────────────────────

    private static void AddOutline(XLWorkbook book, Project project, RundownTimes times, DateTime? clock)
    {
        var sheet = AddSheet(book, "Outline");
        var fields = FieldsOf(project, times, isWhole: true);
        int At(OutlineField field) => fields.IndexOf(field) + 1;
        string Name(OutlineField field, int row) => $"{XLHelper.GetColumnLetterFromNumber(At(field))}{row}";
        string Span(OutlineField field, int from, int to) => $"{Name(field, from)}:{Name(field, to)}";
        bool hasActual = At(OutlineField.Actual) > 0;
        string startFormat = clock is null ? Length : "h:mm:ss";

        AddTitle(sheet, "Step outline", project, fields.Count);
        int head = 1;
        if (FactsOf(project) is { Count: > 0 } facts)
        {
            var line = sheet.Range(++head, 1, head, fields.Count).Merge();
            line.FirstCell().Value = string.Join("     ", facts.Select(f => $"{f.Name}: {f.Value}"));
            line.Style.Font.SetFontSize(9).Font.SetFontColor(XLColor.FromHtml(Soft)).Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
            sheet.Row(head).Height = 18;
        }
        int agreed = times.Target > 0 ? ++head : 0;
        head++;
        AddHeadings(sheet, head, fields.Select(f => f == OutlineField.Start && clock is not null ? "On air" : RundownSheet.NameOf(f)).ToArray());

        // Formulas, so that everything follows if somebody changes a time or floats a row in the spreadsheet.
        string Counted(int from, int to) => $"{Span(OutlineField.Kind, from, to)},\"<>INTRO\",{Span(OutlineField.Status, from, to)},\"<>Floated\"";
        string Lasts(int row) => hasActual ? $"IF({Name(OutlineField.Actual, row)}=\"\",{Name(OutlineField.Planned, row)},{Name(OutlineField.Actual, row)})" : Name(OutlineField.Planned, row);
        int row = head, first = head + 1, before = 0, opened = 0;
        RundownSegment? previous = null;

        void WriteStart()
        {
            var cell = sheet.Cell(row, At(OutlineField.Start));
            if (previous is null) Time(cell, clock?.TimeOfDay.TotalSeconds ?? 0, startFormat);
            else
            {
                var from = Name(OutlineField.Start, before);
                // What the presenter reads takes time on air, but isn't part of the piece.
                cell.FormulaA1 = previous.IsBlock || previous.Kind == SegmentKind.Intro && clock is null ? from : $"{from}+IF({Name(OutlineField.Status, before)}=\"Floated\",0,{Lasts(before)})";
                cell.Style.NumberFormat.Format = startFormat;
            }
        }
        void WriteSum(string label, string color, Func<OutlineField, string> formula)
        {
            row++;
            sheet.Cell(row, At(OutlineField.Title)).SetValue(label).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
            foreach (var field in hasActual ? new[] { OutlineField.Planned, OutlineField.Actual } : new[] { OutlineField.Planned })
            {
                sheet.Cell(row, At(field)).FormulaA1 = formula(field);
                sheet.Cell(row, At(field)).Style.NumberFormat.Format = Length;
            }
            var range = sheet.Range(row, 1, row, fields.Count);
            range.Style.Font.SetBold();
            Fill(range, color);
        }
        void CloseBlock()
        {
            if (opened > 0 && row > opened) WriteSum("DURATION", Subtotal, field => $"SUMIFS({Span(field, opened + 1, row - 1)},{Counted(opened + 1, row - 1)})");
            opened = 0;
        }

        foreach (var line in times.Lines)
        {
            var part = line.Part;
            if (part.IsBlock) CloseBlock();
            row++;
            WriteStart();
            foreach (var field in fields.Where(f => f != OutlineField.Start))
            {
                var cell = sheet.Cell(row, At(field));
                if (field is OutlineField.Planned or OutlineField.Actual)
                {
                    double seconds = field == OutlineField.Planned ? line.Planned : line.Placed;
                    if (!part.IsBlock && seconds > 0) Time(cell, seconds);
                    else cell.Style.NumberFormat.Format = Length;
                }
                else if (field == OutlineField.Number) cell.Value = part.IsBlock ? Blank.Value : line.Number;
                else cell.Value = field == OutlineField.Status ? part.IsBlock ? "" : StatusOf(part) : RundownSheet.TextOf(project, line, field);
                if (cell.Value.IsText && cell.Value.GetText().Length == 0) cell.Value = Blank.Value;
            }
            var whole = sheet.Range(row, 1, row, fields.Count);
            if (part.IsBlock)
            {
                opened = row;
                whole.Style.Font.SetBold();
                Fill(whole, BlockBand);
            }
            else
            {
                Fill(sheet.Range(row, At(OutlineField.Kind), row, At(OutlineField.Kind)), part.IsFloated ? "#E3E5E9" : ToneOf(part.Kind));
                if (!part.IsFloated) Fill(sheet.Range(row, At(OutlineField.Title), row, At(OutlineField.Title)), ToneOf(part.Kind, 0.16));
                if (!part.IsFloated && ToneOf(part.Status) is { } tone) Fill(sheet.Range(row, At(OutlineField.Status), row, At(OutlineField.Status)), tone);
                sheet.Cell(row, At(OutlineField.Title)).Style.Font.SetBold();
                if (line.IsLong) sheet.Cell(row, At(OutlineField.Actual)).Style.Font.SetBold().Font.SetFontColor(XLColor.FromHtml(Red));
                if (part.IsFloated) whole.Style.Font.SetFontColor(XLColor.Gray).Font.SetStrikethrough();
                sheet.Cell(row, At(OutlineField.Kind)).CreateDataValidation().List($"\"{string.Join(",", RundownNames.Kinds.Select(RundownNames.CodeOf))}\"");
                sheet.Cell(row, At(OutlineField.Status)).CreateDataValidation().List($"\"{string.Join(",", Enum.GetValues<SegmentStatus>().Skip(1).Select(RundownNames.NameOf))},Floated\"");
            }
            sheet.Cell(row, At(OutlineField.Kind)).Style.Font.SetBold();
            (before, previous) = (row, part);
        }
        CloseBlock();
        int end = row;
        if (end >= first)
        {
            WriteSum("TOTAL DURATION", Total, field => $"SUMIFS({Span(field, first, end)},{Span(OutlineField.Kind, first, end)},\"<>\",{Counted(first, end)})");
            sheet.Range(row, 1, row, fields.Count).Style.Font.SetFontColor(XLColor.White).Font.SetFontSize(11);
            WriteStart();
        }

        if (agreed > 0)
        {
            var target = sheet.Cell(agreed, At(OutlineField.Planned));
            sheet.Cell(agreed, At(OutlineField.Title)).SetValue("TARGET").Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
            Time(target, times.Target);
            IXLCell rest = target.CellRight(), verdict = rest.CellRight();
            // Once there is something on the timeline the outcome depends on both columns, and it is what it was on this day.
            if (hasActual || end < first)
            {
                Time(rest, Math.Abs(times.Excess));
                verdict.Value = VerdictOf(times).ToUpper();
            }
            else
            {
                var (sum, goal) = (Name(OutlineField.Planned, row), target.Address.ToString());
                rest.FormulaA1 = $"ABS({sum}-{goal})";
                rest.Style.NumberFormat.Format = Length;
                verdict.FormulaA1 = $"IF(ROUND(({sum}-{goal})*86400,0)>0,\"OVER\",IF(ROUND(({sum}-{goal})*86400,0)<0,\"UNDER\",\"ON TIME\"))";
            }
            sheet.Range(agreed, 1, agreed, fields.Count).Style.Font.SetBold();
            if (times.IsOver) sheet.Range(rest, verdict).Style.Font.SetFontColor(XLColor.FromHtml(Red));
        }

        foreach (var (field, width) in new[]
        {
            (OutlineField.Number, 5.5), (OutlineField.Kind, 11.5), (OutlineField.Title, 34), (OutlineField.Planned, 10.5), (OutlineField.Actual, 10.5), (OutlineField.Start, 10.5), (OutlineField.Pictures, 26),
            (OutlineField.Graphics, 24), (OutlineField.OutWords, 28), (OutlineField.Speaker, 18), (OutlineField.Notes, 36), (OutlineField.Status, 11)
        })
            if (At(field) > 0) sheet.Column(At(field)).Width = width;
        foreach (var field in new[] { OutlineField.Number, OutlineField.Kind, OutlineField.Planned, OutlineField.Actual, OutlineField.Start, OutlineField.Status })
            if (At(field) > 0 && row >= first) sheet.Range(agreed > 0 ? agreed : first, At(field), row, At(field)).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        Finish(sheet, project, head, row, fields.Count);
        sheet.SheetView.Freeze(head, At(OutlineField.Title));
    }

    private static void AddScript(XLWorkbook book, Project project, RundownTimes times)
    {
        if (times.Lines.All(l => l.Part.Script.Trim().Length == 0))
            return;
        var sheet = AddSheet(book, "Script");
        AddTitle(sheet, "Script", project, 7);
        AddHeadings(sheet, 2, "No.", "Type", "Title", "Who", "Script", "Words", "Reads in");
        int row = 2;
        foreach (var line in Spoken(times))
        {
            row++;
            var part = line.Part;
            sheet.Cell(row, 2).Value = RundownSheet.TextOf(project, line, OutlineField.Kind);
            sheet.Cell(row, 3).Value = part.IsBlock ? part.Title : RundownNames.TitleOf(part);
            if (part.IsBlock)
            {
                sheet.Range(row, 1, row, 7).Style.Font.SetBold();
                Fill(sheet.Range(row, 1, row, 7), BlockBand);
                continue;
            }
            sheet.Cell(row, 1).Value = line.Number;
            sheet.Cell(row, 4).Value = RundownSheet.TextOf(project, line, OutlineField.Speaker);
            sheet.Cell(row, 5).SetValue(part.Script.Trim()).Style.Font.SetFontSize(11);
            sheet.Cell(row, 6).Value = part.WordCount;
            Time(sheet.Cell(row, 7), part.ReadingSeconds(project.Story.WordsPerMinute));
            Fill(sheet.Range(row, 2, row, 2), part.IsFloated ? "#E3E5E9" : ToneOf(part.Kind));
            sheet.Range(row, 2, row, 3).Style.Font.SetBold();
            if (part.IsFloated) sheet.Range(row, 1, row, 7).Style.Font.SetFontColor(XLColor.Gray).Font.SetStrikethrough();
        }
        Widths(sheet, 5.5, 11.5, 26, 18, 92, 8, 10.5);
        foreach (int column in new[] { 1, 2, 6, 7 }) sheet.Range(3, column, row, column).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center);
        sheet.Range(3, 1, row, 7).Style.Alignment.SetVertical(XLAlignmentVerticalValues.Top);
        Finish(sheet, project, 2, row, 7);
    }

    private static void AddGraphics(XLWorkbook book, Project project)
    {
        var graphics = GraphicsOf(project);
        if (graphics.Count == 0)
            return;
        var sheet = AddSheet(book, "Graphics");
        AddTitle(sheet, "Graphics", project, 5);
        AddHeadings(sheet, 2, "In", "Out", "Graphic", "First line", "Second line");
        for (int i = 0; i < graphics.Count; i++)
        {
            var g = graphics[i];
            sheet.Cell(i + 3, 1).Value = TimeCode.Format(g.Start, project.Fps);
            sheet.Cell(i + 3, 2).Value = TimeCode.Format(g.End, project.Fps);
            sheet.Cell(i + 3, 3).Value = g.Kind;
            sheet.Cell(i + 3, 4).SetValue(g.First).Style.Font.SetBold();
            sheet.Cell(i + 3, 5).Value = g.Second;
        }
        Widths(sheet, 13, 13, 18, 46, 46);
        Finish(sheet, project, 2, graphics.Count + 2, 5);
    }

    private static void AddSources(XLWorkbook book, Project project)
    {
        var sources = SourcesOf(project);
        if (sources.Count == 0)
            return;
        var sheet = AddSheet(book, "Sources");
        AddTitle(sheet, "Sources", project, 10);
        AddHeadings(sheet, 2, "File", "Supplied by", "Permission", "Embargoed until", "Credit", "Who appears", "Place", "Used", "At", "Notes");
        for (int i = 0; i < sources.Count; i++)
        {
            var (clip, uses) = (sources[i].Clip, sources[i].Uses);
            int row = i + 3;
            sheet.Cell(row, 1).SetValue(clip.DisplayName).Style.Font.SetBold();
            sheet.Cell(row, 2).Value = clip.Source;
            sheet.Cell(row, 3).Value = RundownNames.NameOf(clip.Rights);
            if (clip.EmbargoUntil is { } until) sheet.Cell(row, 4).Value = until;
            sheet.Cell(row, 5).Value = clip.CreditText;
            sheet.Cell(row, 6).Value = string.Join(", ", new[] { clip.Speaker, clip.SpeakerRole }.Where(t => t.Length > 0));
            sheet.Cell(row, 7).Value = clip.Location;
            if (uses.Count > 0) Time(sheet.Cell(row, 8), FrameRates.ToSeconds(sources[i].Frames, project.Fps));
            sheet.Cell(row, 9).Value = string.Join("\n", uses.Select(u => $"{TimeCode.Format(u.Start, project.Fps)} – {TimeCode.Format(u.End, project.Fps)}"));
            sheet.Cell(row, 10).Value = clip.Notes;
        }
        Widths(sheet, 32, 24, 17, 18, 26, 28, 22, 10.5, 27, 38);
        Finish(sheet, project, 2, sources.Count + 2, 10);
    }

    private static void Widths(IXLWorksheet sheet, params double[] widths)
    {
        for (int i = 0; i < widths.Length; i++)
            sheet.Column(i + 1).Width = widths[i];
    }

    /// <summary>What all the sheets have in common: rules, headings that stay in sight and how it is printed.</summary>
    private static void Finish(IXLWorksheet sheet, Project project, int head, int last, int columns)
    {
        var range = sheet.Range(head, 1, Math.Max(head, last), columns);
        range.Style.Alignment.SetWrapText(true).Border.SetInsideBorder(XLBorderStyleValues.Thin).Border.SetInsideBorderColor(XLColor.FromHtml(Lines)).Border.SetOutsideBorder(XLBorderStyleValues.Thin).Border.SetOutsideBorderColor(XLColor.FromHtml(Lines));
        sheet.SheetView.FreezeRows(head);
        var page = sheet.PageSetup;
        (page.PaperSize, page.PageOrientation, page.PagesWide, page.PagesTall, page.CenterHorizontally) = (XLPaperSize.A4Paper, XLPageOrientation.Landscape, 1, 0, true);
        (page.Margins.Left, page.Margins.Right, page.Margins.Top, page.Margins.Bottom) = (0.4, 0.4, 0.45, 0.6);
        page.SetRowsToRepeatAtTop(head, head);
        page.Footer.Left.AddText(TitleOf(project).Replace("&", "&&"));
        page.Footer.Right.AddText(XLHFPredefinedText.PageNumber);
        page.Footer.Right.AddText(" / ");
        page.Footer.Right.AddText(XLHFPredefinedText.NumberOfPages);
    }
}
