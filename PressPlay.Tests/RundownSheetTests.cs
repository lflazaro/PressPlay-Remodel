using PressPlay.Models;

namespace PressPlay.Tests;

/// <summary>Outlines that come from a spreadsheet, whatever the newsroom calls its columns.</summary>
public class RundownSheetTests
{
    private static List<RundownSegment> Read(string text) => RundownSheet.Read(RundownSheet.CellsOf(text));

    [Fact]
    public void Cells_with_line_breaks_and_quotes_are_read_as_a_spreadsheet_copies_them()
    {
        var rows = RundownSheet.CellsOf("A\t\"two\r\nlines\"\tC\r\n\"She said \"\"no\"\"\"\tE\r\n\r\n\"We leave\", she said\tH\r\n");
        Assert.Equal(new[] { "A", "two\nlines", "C" }, rows[0]);
        Assert.Equal(new[] { "She said \"no\"", "E" }, rows[1]);
        Assert.Equal(new[] { "\"We leave\", she said", "H" }, rows[2]);
        Assert.Equal(3, rows.Count);
    }

    [Fact]
    public void A_programme_in_Spanish()
    {
        var rows = Read("""
            ESCALETA INFORMATIVO	14/03
            Nº	Hora	Duración	Formato	Noticia / Título	Rótulo	Loc.	Observaciones
            BLOQUE 1: Local
            1	15:00:00	0:00:30	VTR	Cabecera
            2	15:00:30	0:00:45	PLATÓ	Saludo		Ana	De pie
            3	15:01:15	0:01:30	COLAS	Cierre del mercado	90 años	Luis	Archivo 1936
            4		0:00:20	Tiempo muerto	Relleno
            TOTAL BLOQUE		0:03:05
            Bloque 2		 	 	Cultura
            5	15:04:20	2:00	DIRECTO	Estreno en el teatro
            """.Replace("            ", ""));
        Assert.Equal(new[] { SegmentKind.Block, SegmentKind.Tape, SegmentKind.Studio, SegmentKind.VoiceOver, SegmentKind.Tape, SegmentKind.Block, SegmentKind.Live }, rows.Select(r => r.Kind));
        Assert.Equal(new[] { "Local", "Cabecera", "Saludo", "Cierre del mercado", "Relleno", "Cultura", "Estreno en el teatro" }, rows.Select(r => r.Title));
        Assert.Equal(new double[] { 0, 30, 45, 90, 20, 0, 120 }, rows.Select(r => r.PlannedSeconds));
        Assert.Equal(("90 años", "Luis", "Archivo 1936"), (rows[3].Graphics, rows[3].Speaker, rows[3].Notes));
        // A mark nobody has explained to the program isn't lost.
        Assert.Equal("Tiempo muerto", rows[4].Notes);
    }

    [Fact]
    public void A_piece_in_English_with_its_columns_in_another_order()
    {
        var rows = Read("""
            Title	Type	Script	Who speaks	Time	Status	Video	Out cue
            Opening	VO	The market has closed.		0:12	recorded	Harbour, wide
            Rosa	SOT	"We have nowhere to go."	Rosa Iglesias	0:10	Approved
            Extra	VO	Too long already.		0:15	Floated
            Total duration				0:37
            """.Replace("            ", ""));
        Assert.Equal(new[] { SegmentKind.VoiceOver, SegmentKind.Soundbite, SegmentKind.VoiceOver }, rows.Select(r => r.Kind));
        Assert.Equal(new[] { SegmentStatus.Recorded, SegmentStatus.Approved, SegmentStatus.ToDo }, rows.Select(r => r.Status));
        Assert.Equal(new[] { false, false, true }, rows.Select(r => r.IsFloated));
        Assert.Equal(("Harbour, wide", "Rosa Iglesias"), (rows[0].Pictures, rows[1].Speaker));
    }

    [Fact]
    public void Without_headings_the_columns_are_guessed_from_what_they_hold()
    {
        var rows = Read("1\tVO\t0:15\tThe market closes\twide shots\n2\tSOT\t0:10\tRosa Iglesias\n3\tVO\t0:20\tThe council answers\tarchive");
        Assert.Equal(new[] { SegmentKind.VoiceOver, SegmentKind.Soundbite, SegmentKind.VoiceOver }, rows.Select(r => r.Kind));
        Assert.Equal(new[] { "The market closes", "Rosa Iglesias", "The council answers" }, rows.Select(r => r.Title));
        Assert.Equal(new double[] { 15, 10, 20 }, rows.Select(r => r.PlannedSeconds));
        Assert.Equal(new[] { "wide shots", "", "archive" }, rows.Select(r => r.Notes));
    }

    [Fact]
    public void Texts_can_be_on_a_sheet_of_their_own()
    {
        var scripts = RundownSheet.ScriptsOf(RundownSheet.CellsOf("No.\tTitle\tScript\n1\tOpening\tThe market has closed.\n3\tEnd\tGood night."));
        Assert.Equal(2, scripts.Count);
        var rows = RundownSheet.Read(RundownSheet.CellsOf("No.\tType\tTitle\n1\tVO\tOpening\n2\tSOT\tRosa\n3\tTAG\tEnd"), scripts);
        Assert.Equal(new[] { "The market has closed.", "", "Good night." }, rows.Select(r => r.Script));
        Assert.Empty(RundownSheet.ScriptsOf(RundownSheet.CellsOf("No.\tTitle\n1\tOpening")));
    }

    [Fact]
    public void What_is_copied_can_be_pasted_back()
    {
        var project = new Project();
        foreach (var row in new[]
        {
            new RundownSegment { Kind = SegmentKind.Block, Title = "The market" },
            new RundownSegment { Kind = SegmentKind.VoiceOver, Title = "Opening", Script = "Ninety \"good\" years\nend today, and nobody knows what comes next.", PlannedSeconds = 12, Status = SegmentStatus.Edited, Pictures = "Harbour", Notes = "Archive\t1936" },
            new RundownSegment { Kind = SegmentKind.Soundbite, Title = "Rosa", Speaker = "Rosa Iglesias", PlannedSeconds = 95, OutWords = "nowhere to go" },
            new RundownSegment { Kind = SegmentKind.Studio, Title = "Goodbye", PlannedSeconds = 3700 }
        })
            project.Rundown.Add(row);

        var back = Read(RundownSheet.Write(project, RundownTimes.Of(project).Lines));
        Assert.Equal(project.Rundown.Select(Everything), back.Select(Everything));

        static object Everything(RundownSegment r) => (r.Kind, r.Title, r.Script, r.Speaker, r.PlannedSeconds, r.Status, r.Pictures, r.OutWords, r.Notes, r.IsFloated);
    }

    [Fact]
    public void Nothing_that_looks_like_an_outline_gives_no_rows()
    {
        Assert.Empty(Read(""));
        Assert.Empty(Read("12\t34\n56\t78"));
    }
}
