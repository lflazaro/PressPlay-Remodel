using System.IO;
using System.Text;
using ClosedXML.Excel;
using PressPlay.Editing;
using PressPlay.Export;
using PressPlay.Models;

namespace PressPlay.Tests;

/// <summary>Outlines to and from other programs.</summary>
public sealed class OutlineFileTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static Project Programme()
    {
        var project = new Project { Name = "Evening", Fps = 25 };
        (project.Story.Reporter, project.Story.TargetSeconds, project.Story.AirDate) = ("Ana Ruiz", 300, new DateTime(2026, 5, 4, 21, 0, 0));
        foreach (var row in new[]
        {
            new RundownSegment { Kind = SegmentKind.Block, Title = "Opening" },
            new RundownSegment { Kind = SegmentKind.Tape, Title = "Titles", PlannedSeconds = 30, OutWords = "music" },
            new RundownSegment { Kind = SegmentKind.Studio, Title = "Welcome", PlannedSeconds = 45, Script = "Good evening.\nThis is the news.", Speaker = "Luis" },
            new RundownSegment { Kind = SegmentKind.Block, Title = "The market" },
            new RundownSegment { Kind = SegmentKind.Tape, Title = "Report", PlannedSeconds = 95, Pictures = "MARKET_01", Notes = "Archive", Status = SegmentStatus.Edited },
            new RundownSegment { Kind = SegmentKind.Live, Title = "From the harbour", PlannedSeconds = 60, IsFloated = true },
            new RundownSegment { Kind = SegmentKind.Studio, Title = "Goodbye", PlannedSeconds = 20, Graphics = "Credits" }
        })
            project.Rundown.Add(row);
        return project;
    }

    private static object Everything(RundownSegment r) => (r.Kind, r.Title, r.PlannedSeconds, r.Script, r.Speaker, r.Pictures, r.Graphics, r.OutWords, r.Notes, r.IsFloated, r.Status);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_outline_in_Excel_adds_up_and_comes_back_the_same(bool withClock)
    {
        var project = Programme();
        var file = _folder["Outline.xlsx"];
        OutlineExport.ToExcel(project, file, withClock);
        Assert.Equal(project.Rundown.Select(Everything), OutlineImport.Read(file).Select(Everything));

        using var book = new XLWorkbook(file);
        var sheet = book.Worksheet("Outline");
        // The result of the formulas is in the file, and it is what the program says.
        double Seconds(string label, int right) => sheet.CellsUsed(c => c.GetString() == label).Single().CellRight(right).CachedValue.GetUnifiedNumber() * 86400;
        var times = RundownTimes.Of(project);
        Assert.Equal(times.Planned, Seconds("TOTAL DURATION", 1), 3);
        Assert.Equal(new double[] { 75, 115 }, sheet.CellsUsed(c => c.GetString() == "DURATION").Select(c => Math.Round(c.CellRight().CachedValue.GetUnifiedNumber() * 86400)));
        double start = withClock ? 21 * 3600 : 0;
        Assert.Equal(start + times.Lines[6].Start, Seconds("Goodbye", 2), 3);
        Assert.Contains(book.Worksheets, s => s.Name == "Script");
        Assert.DoesNotContain(book.Worksheets, s => s.Name is "Graphics" or "Sources");
    }

    [Fact]
    public void The_paper_version_is_a_PDF()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        OutlineExport.ToPdf(Programme(), _folder["Outline.pdf"]);
        var bytes = File.ReadAllBytes(_folder["Outline.pdf"]);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.True(bytes.Length > 5000);
        OutlineExport.ToPdf(new Project(), _folder["Empty.pdf"]);
        Assert.True(File.Exists(_folder["Empty.pdf"]));
    }

    [Fact]
    public void Graphics_and_sources_are_listed_with_their_moments()
    {
        var project = Project.CreateDefault();
        ProjectClip a = new(@"C:\media\a.mp4"), b = new(@"C:\media\b.mp4"), c = new(@"C:\media\c.mp4");
        foreach (var clip in new[] { c, b, a }) project.Clips.Add(clip);
        void Put(int track, ProjectClip clip, int from, int length) => project.Tracks[track].Items.Add(track == 1 ? new TrackItem { ClipId = clip.Id, Position = from, Length = length } : new AudioTrackItem { ClipId = clip.Id, Position = from, Length = length });
        Put(1, a, 0, 50);
        Put(2, a, 10, 60);
        Put(1, b, 70, 30);
        Put(1, a, 100, 25);
        project.Tracks[0].Items.Add(new GraphicTrackItem { Kind = GraphicKind.LowerThird, Title = "Rosa Iglesias", Subtitle = "Fishmonger", Position = 20, Length = 50 });
        project.Tracks[0].Items.Add(new GraphicTrackItem { Kind = GraphicKind.Tag, Title = "LIVE", Length = 10, IsEnabled = false });

        var sources = OutlineExport.SourcesOf(project);
        Assert.Equal(new[] { a, b, c }, sources.Select(s => s.Clip));
        // Picture and sound that overlap are one use.
        Assert.Equal(new[] { (0, 70), (100, 125) }, sources[0].Uses);
        Assert.Equal((95, 0), (sources[0].Frames, sources[2].Frames));
        var graphic = Assert.Single(OutlineExport.GraphicsOf(project));
        Assert.Equal((20, 70, "Rosa Iglesias", "Fishmonger"), (graphic.Start, graphic.End, graphic.First, graphic.Second));
    }

    [Fact]
    public void A_sheet_made_by_somebody_else()
    {
        using (var book = new XLWorkbook())
        {
            var cover = book.AddWorksheet("Portada");
            cover.Cell(1, 1).Value = "INFORMATIVO";
            var sheet = book.AddWorksheet("Escaleta");
            sheet.Cell(2, 2).Value = "ESCALETA";
            foreach (var (name, i) in new[] { "Hora", "Dura", "Formato", "Noticia", "Observaciones" }.Select((n, i) => (n, i))) sheet.Cell(4, i + 2).Value = name;
            void Row(int row, double start, double length, string kind, string title, string notes = "")
            {
                sheet.Cell(row, 2).Value = start / 86400;
                sheet.Cell(row, 3).Value = TimeSpan.FromSeconds(length);
                sheet.Cell(row, 2).Style.NumberFormat.Format = "hh:mm:ss";
                sheet.Cell(row, 4).Value = kind;
                sheet.Cell(row, 5).Value = title;
                sheet.Cell(row, 6).Value = notes;
            }
            sheet.Cell(5, 2).Value = "BLOQUE 1";
            sheet.Cell(5, 5).Value = "Local";
            Row(6, 54000, 30, "VTR", "Cabecera");
            Row(7, 54030, 100, "COLAS", "Cierre del mercado", "Archivo");
            Row(8, 0, 9, "VTR", "Oculta");
            sheet.Row(8).Hide();
            sheet.Cell(9, 2).Value = "TOTAL";
            sheet.Cell(9, 3).Value = TimeSpan.FromSeconds(130);
            book.SaveAs(_folder["otra.xlsx"]);
        }
        using (var book = new XLWorkbook())
        {
            // Without headings, the sheet with most in it.
            book.AddWorksheet("Cover").Cell(1, 1).Value = "NEWS";
            var sheet = book.AddWorksheet("Today");
            foreach (var (text, i) in new[] { "VO", "The market closes", "SOT", "Rosa" }.Select((t, i) => (t, i))) sheet.Cell(i / 2 + 1, i % 2 + 1).Value = text;
            book.AddWorksheet("Empty");
            book.SaveAs(_folder["plain.xlsx"]);
        }
        Assert.Equal(new[] { "The market closes", "Rosa" }, OutlineImport.Read(_folder["plain.xlsx"]).Select(r => r.Title));
        using (var book = new XLWorkbook())
        {
            book.AddWorksheet("Empty");
            book.SaveAs(_folder["empty.xlsx"]);
        }
        Assert.Empty(OutlineImport.Read(_folder["empty.xlsx"]));
        var rows = OutlineImport.Read(_folder["otra.xlsx"]);
        Assert.Equal(new[] { (SegmentKind.Block, "Local", 0.0), (SegmentKind.Tape, "Cabecera", 30), (SegmentKind.VoiceOver, "Cierre del mercado", 100) }, rows.Select(r => (r.Kind, r.Title, r.PlannedSeconds)));
        Assert.Equal("Archivo", rows[2].Notes);
    }

    [Fact]
    public void Text_files_as_each_country_writes_them()
    {
        File.WriteAllBytes(_folder["a.csv"], Encoding.Latin1.GetBytes("Formato;Título;Duración;Observaciones\r\nPLATÓ;\"Saludo; de pie\";0:45;Año\r\nVTR;Cabecera;1:10;\r\n"));
        File.WriteAllText(_folder["b.csv"], "Type,Title,Duration\n VO,Opening,0:12\nSOT,\"Rosa, the fishmonger\",0:10\n");
        File.WriteAllText(_folder["c.txt"], "VO: The market closes.\n\nSOT (Rosa): We leave.");
        File.WriteAllText(_folder["d.txt"], "Type\tTitle\nVO\tOpening");
        Assert.Equal(new[] { (SegmentKind.Studio, "Saludo; de pie", 45.0, "Año"), (SegmentKind.Tape, "Cabecera", 70, "") }, OutlineImport.Read(_folder["a.csv"]).Select(r => (r.Kind, r.Title, r.PlannedSeconds, r.Notes)));
        Assert.Equal(new[] { "Opening", "Rosa, the fishmonger" }, OutlineImport.Read(_folder["b.csv"]).Select(r => r.Title));
        Assert.Equal(new[] { "The market closes.", "We leave." }, OutlineImport.Read(_folder["c.txt"]).Select(r => r.Script));
        Assert.Equal("Opening", Assert.Single(OutlineImport.Read(_folder["d.txt"])).Title);
    }
}
