using PressPlay.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PressPlay.Export;

public static partial class OutlineExport
{
    /// <param name="withClock">Times of the day, if the story has an air time, instead of times from zero.</param>
    public static void ToPdf(Project project, string file, bool withClock = true)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var times = RundownTimes.Of(project);
        var graphics = GraphicsOf(project);
        var sources = SourcesOf(project).Where(s => s.Uses.Count > 0).ToList();
        bool hasScript = times.Lines.Any(l => l.Part.Script.Trim().Length > 0);

        Document.Create(document =>
        {
            if (times.Lines.Count > 0 || !hasScript && graphics.Count == 0 && sources.Count == 0)
                document.Page(page => Dress(page, project, "Step outline", PageSizes.A4.Landscape()).Element(c => Outline(c, project, times, ClockOf(project, withClock))));
            if (hasScript)
                document.Page(page => Dress(page, project, "Script", PageSizes.A4).Element(c => Script(c, project, times)));
            if (graphics.Count > 0 || sources.Count > 0)
                document.Page(page => Dress(page, project, graphics.Count == 0 ? "Sources" : sources.Count == 0 ? "Graphics" : "Graphics and sources", PageSizes.A4).Column(column =>
                {
                    column.Spacing(16);
                    if (graphics.Count > 0) column.Item().Element(c => Graphics(c, project, graphics));
                    if (sources.Count > 0) column.Item().Element(c => Sources(c, project, sources));
                }));
        }).WithMetadata(new DocumentMetadata { Title = $"{TitleOf(project)} - Step outline", Author = project.Story.Reporter, Creator = "PressPlay", Producer = "PressPlay" }).GeneratePdf(file);
    }

    /// <summary>The band with the title, the foot with the number of the page, and between them the room for the rest.</summary>
    private static IContainer Dress(PageDescriptor page, Project project, string name, PageSize size)
    {
        page.Size(size);
        page.MarginHorizontal(28);
        page.MarginVertical(24);
        page.DefaultTextStyle(t => t.FontFamily("Segoe UI").FontSize(9).FontColor(Ink));
        page.Header().PaddingBottom(8).Background(Band).PaddingHorizontal(10).PaddingVertical(5).Row(row =>
        {
            row.RelativeItem().AlignMiddle().Text(t =>
            {
                t.Span(name.ToUpper()).FontSize(9).SemiBold().LetterSpacing(0.04f);
                t.Span("   ");
                t.Span(TitleOf(project)).FontSize(15).Bold();
            });
            if (project.Brand.StationName.Trim() is { Length: > 0 } station) row.AutoItem().AlignMiddle().Text(station).FontSize(10).SemiBold();
        });
        page.Footer().PaddingTop(6).DefaultTextStyle(t => t.FontSize(7.5f).FontColor(Soft)).Row(row =>
        {
            row.RelativeItem().Text(DateTime.Now.ToString("g"));
            row.AutoItem().Text(t =>
            {
                t.CurrentPageNumber();
                t.Span(" / ");
                t.TotalPages();
            });
        });
        return page.Content();
    }

    private static IContainer Head(IContainer cell) => cell.Border(0.5f).BorderColor(Lines).Background(Heading).PaddingVertical(3).PaddingHorizontal(4).AlignMiddle().DefaultTextStyle(t => t.FontSize(7.5f).Bold());

    private static IContainer Cell(IContainer cell, string? color = null) => (color is null ? cell : cell.Background(color)).Border(0.5f).BorderColor(Lines).PaddingVertical(3).PaddingHorizontal(4).AlignMiddle();

    private static void Headings(TableDescriptor table, params string[] names) => table.Header(h =>
    {
        foreach (var name in names) Head(h.Cell()).Text(name.ToUpper());
    });

    // ── The outline ─────────────────────────────────────────────────────────

    private static void Outline(IContainer container, Project project, RundownTimes times, DateTime? clock) => container.Column(column =>
    {
        column.Spacing(8);
        var facts = FactsOf(project);
        if (times.Target > 0) facts.Add(("Target", TimeCode.FormatShort(times.Target)));
        if (times.Planned > 0) facts.Add(("Planned", TimeCode.FormatShort(times.Planned)));
        if (times.Placed > 0) facts.Add(("Actual", TimeCode.FormatShort(times.Placed)));
        if (times.Target > 0 && times.Lines.Count > 0) facts.Add(VerdictOf(times) switch { "over" => ("Over", TimeCode.FormatShort(times.Excess)), "under" => ("Under", TimeCode.FormatShort(-times.Excess)), _ => ("", "On time") });
        if (facts.Count > 0)
            column.Item().Row(row =>
            {
                row.Spacing(18);
                foreach (var (name, value) in facts)
                    row.AutoItem().Column(c =>
                    {
                        c.Item().Text(name).FontSize(7).FontColor(Soft);
                        c.Item().Text(value).SemiBold().FontColor(name == "Over" && times.IsOver ? Red : Ink);
                    });
            });
        if (times.Lines.Count == 0)
        {
            column.Item().Text("The outline is empty.").FontColor(Soft);
            return;
        }

        var fields = FieldsOf(project, times, isWhole: false);
        uint wide = (uint)fields.Count;
        column.Item().Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                foreach (var field in fields)
                    if (field == OutlineField.Number) c.ConstantColumn(20);
                    else if (field == OutlineField.Kind) c.ConstantColumn(50);
                    else if (field is OutlineField.Planned or OutlineField.Actual or OutlineField.Start) c.ConstantColumn(44);
                    else if (field == OutlineField.Status) c.ConstantColumn(50);
                    else c.RelativeColumn(field == OutlineField.Title ? 2.1f : field == OutlineField.Speaker ? 1 : 1.5f);
            });
            table.Header(h =>
            {
                foreach (var field in fields)
                {
                    var cell = Head(h.Cell());
                    (IsCentred(field) ? cell.AlignCenter() : cell).Text(field == OutlineField.Number ? "№" : (field == OutlineField.Start && clock is not null ? "On air" : RundownSheet.NameOf(field)).ToUpper());
                }
            });

            void Sum(string label, RundownLine? block, string color, string ink)
            {
                IContainer Piece(uint columns) => table.Cell().ColumnSpan(columns).Background(color).BorderHorizontal(0.5f).BorderColor(Lines).PaddingVertical(3).PaddingHorizontal(4).AlignMiddle().DefaultTextStyle(t => t.Bold().FontColor(ink));
                Piece(3).AlignRight().Text(label);
                Piece(1).AlignCenter().Text(TimeCode.FormatShort(block?.Planned ?? times.Planned));
                double placed = block?.Placed ?? times.Placed;
                if (fields.Contains(OutlineField.Actual)) Piece(1).AlignCenter().Text(placed > 0 ? TimeCode.FormatShort(placed) : "");
                Piece(1).AlignCenter().Text(clock is null || block is not null ? "" : At(times.Lines.Where(l => l.Part is { IsBlock: false, IsFloated: false }).Sum(l => l.Seconds)));
                Piece((uint)(fields.Count - fields.IndexOf(OutlineField.Start) - 1)).Text("");
            }
            string At(double seconds) => (clock!.Value + TimeSpan.FromSeconds(Math.Round(seconds))).ToString("H:mm:ss");

            RundownLine? open = null;
            foreach (var line in times.Lines)
            {
                var part = line.Part;
                if (part.IsBlock)
                {
                    if (open is not null) Sum("DURATION", open, Subtotal, Ink);
                    open = line;
                    Cell(table.Cell(), BlockBand).Text("");
                    Cell(table.Cell(), BlockBand).AlignCenter().Text($"BLOCK {line.Number}").FontSize(7.5f).Bold();
                    Cell(table.Cell().ColumnSpan(wide - 2), BlockBand).Text(part.Title).Bold();
                    continue;
                }
                foreach (var field in fields)
                {
                    var tone = part.IsFloated ? null : field switch { OutlineField.Kind => ToneOf(part.Kind), OutlineField.Title => ToneOf(part.Kind, 0.16), OutlineField.Status => ToneOf(part.Status), _ => null };
                    var text = field switch
                    {
                        OutlineField.Status => StatusOf(part),
                        OutlineField.Start when part.IsFloated => "",
                        OutlineField.Start when clock is not null => At(line.Airs),
                        OutlineField.Title => RundownNames.TitleOf(part),
                        _ => RundownSheet.TextOf(project, line, field)
                    };
                    var cell = Cell(table.Cell(), tone);
                    var words = (IsCentred(field) ? cell.AlignCenter() : cell).Text(text);
                    if (field is OutlineField.Kind or OutlineField.Status) words.FontSize(7.5f);
                    if (field is OutlineField.Kind or OutlineField.Title) words.Bold();
                    if (field == OutlineField.Actual && line.IsLong) words.Bold().FontColor(Red);
                    if (part.IsFloated) words.FontColor(Soft).Strikethrough();
                }
            }
            if (open is not null) Sum("DURATION", open, Subtotal, Ink);
            Sum("TOTAL DURATION", null, Total, "#FFFFFF");
        });
    });

    private static bool IsCentred(OutlineField field) => field is OutlineField.Number or OutlineField.Kind or OutlineField.Planned or OutlineField.Actual or OutlineField.Start or OutlineField.Status;

    // ── The rest of the pages ───────────────────────────────────────────────

    /// <summary>The text to be read, large and with room to write next to it.</summary>
    private static void Script(IContainer container, Project project, RundownTimes times) => container.Column(column =>
    {
        foreach (var line in Spoken(times).Where(l => !l.Part.IsFloated))
        {
            var part = line.Part;
            if (part.IsBlock)
            {
                column.Item().PaddingTop(6).Background(BlockBand).PaddingHorizontal(6).PaddingVertical(3).Text($"BLOCK {line.Number}   {part.Title}").Bold();
                continue;
            }
            column.Item().EnsureSpace(54).BorderBottom(0.5f).BorderColor(Lines).PaddingVertical(8).Row(row =>
            {
                row.ConstantItem(128).PaddingRight(10).Column(c =>
                {
                    c.Spacing(2);
                    c.Item().Row(r =>
                    {
                        r.AutoItem().Background(ToneOf(part.Kind)).PaddingHorizontal(5).PaddingVertical(1).Text(RundownNames.CodeOf(part.Kind)).FontSize(7.5f).Bold();
                        r.AutoItem().PaddingLeft(5).AlignMiddle().Text(line.Number.ToString()).FontSize(8).FontColor(Soft);
                    });
                    c.Item().Text(RundownNames.TitleOf(part)).SemiBold();
                    if (RundownSheet.TextOf(project, line, OutlineField.Speaker).Trim() is { Length: > 0 } who) c.Item().Text(who).FontSize(8.5f);
                    c.Item().Text($"{part.WordCount} words, {TimeCode.FormatShort(part.ReadingSeconds(project.Story.WordsPerMinute))}").FontSize(7.5f).FontColor(Soft);
                });
                row.RelativeItem().Text(part.Script.Trim()).FontSize(12).LineHeight(1.45f);
            });
        }
    });

    private static void Graphics(IContainer container, Project project, List<GraphicLine> graphics) => container.Table(table =>
    {
        table.ColumnsDefinition(d =>
        {
            d.ConstantColumn(62);
            d.ConstantColumn(62);
            d.ConstantColumn(86);
            d.RelativeColumn();
            d.RelativeColumn();
        });
        Headings(table, "In", "Out", "Graphic", "First line", "Second line");
        foreach (var g in graphics)
        {
            Cell(table.Cell()).Text(TimeCode.Format(g.Start, project.Fps));
            Cell(table.Cell()).Text(TimeCode.Format(g.End, project.Fps));
            Cell(table.Cell()).Text(g.Kind);
            Cell(table.Cell()).Text(g.First).SemiBold();
            Cell(table.Cell()).Text(g.Second);
        }
    });

    private static void Sources(IContainer container, Project project, List<SourceLine> sources) => container.Table(table =>
    {
        table.ColumnsDefinition(d =>
        {
            d.RelativeColumn(1.2f);
            d.RelativeColumn();
            d.ConstantColumn(86);
            d.RelativeColumn();
            d.ConstantColumn(40);
        });
        Headings(table, "File", "Supplied by", "Permission", "Credit", "Used");
        foreach (var s in sources)
        {
            Cell(table.Cell()).Text(s.Clip.DisplayName).SemiBold();
            Cell(table.Cell()).Text(s.Clip.Source);
            Cell(table.Cell()).Text(RundownNames.NameOf(s.Clip.Rights) + (s.Clip is { Rights: RightsStatus.Embargoed, EmbargoUntil: { } until } ? $"\nuntil {until:g}" : ""));
            Cell(table.Cell()).Text(s.Clip.CreditText);
            Cell(table.Cell()).AlignCenter().Text(TimeCode.FormatShort(FrameRates.ToSeconds(s.Frames, project.Fps)));
        }
    });
}
