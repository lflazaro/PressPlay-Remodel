using PressPlay.Models;

namespace PressPlay.Tests;

public class RundownTextTests
{
    [Theory]
    [InlineData("vo", SegmentKind.VoiceOver)]
    [InlineData("Voice-over", SegmentKind.VoiceOver)]
    [InlineData(" OFF ", SegmentKind.VoiceOver)]
    [InlineData("colas", SegmentKind.VoiceOver)]
    [InlineData("SOT", SegmentKind.Soundbite)]
    [InlineData("Total", SegmentKind.Soundbite)]
    [InlineData("Entradilla", SegmentKind.StandUp)]
    [InlineData("NATS", SegmentKind.NaturalSound)]
    [InlineData("directo", SegmentKind.Live)]
    [InlineData("gráfico", SegmentKind.Graphic)]
    [InlineData("plató", SegmentKind.Studio)]
    [InlineData("V+C", SegmentKind.Tape)]
    [InlineData("cierre", SegmentKind.Closing)]
    [InlineData("Paso", SegmentKind.Intro)]
    public void Marks_of_the_trade_are_known_in_both_languages(string mark, SegmentKind kind) => Assert.Equal(kind, RundownText.KindOf(mark));

    [Fact]
    public void Every_kind_understands_its_own_name_and_code()
    {
        foreach (var kind in RundownNames.Kinds)
        {
            Assert.Equal(kind, RundownText.KindOf(RundownNames.NameOf(kind)));
            Assert.Equal(kind, RundownText.KindOf(RundownNames.CodeOf(kind)));
        }
        Assert.Null(RundownText.KindOf("weather"));
        Assert.Null(RundownText.KindOf(""));
    }

    [Theory]
    [InlineData("BLOCK 1", "")]
    [InlineData("Block 2: Reactions", "Reactions")]
    [InlineData("BLOQUE II - Cultura", "Cultura")]
    [InlineData("  Bloque: Deportes ", "Deportes")]
    [InlineData("Block of flats collapses", null)]
    [InlineData("Blocked roads", null)]
    [InlineData("The second block: water", null)]
    public void Headings_of_blocks_are_told_from_ordinary_lines(string line, string? name) => Assert.Equal(name, RundownText.BlockOf(line));

    [Fact]
    public void A_script_becomes_rows()
    {
        var rows = RundownText.Parse("""
            INTRO: The market closes today.

            VO: Ninety years after it opened,
            the harbour market has closed its doors.
            SOT (Rosa Iglesias, fishmonger): "We have nowhere to go."

            BLOCK 2: Reactions
            STAND-UP:
            This is where the stalls were.

            The council has promised a new building.

            «No creemos nada.»
            """);
        Assert.Equal(new[] { SegmentKind.Intro, SegmentKind.VoiceOver, SegmentKind.Soundbite, SegmentKind.Block, SegmentKind.StandUp, SegmentKind.VoiceOver, SegmentKind.Soundbite }, rows.Select(r => r.Kind));
        Assert.Equal("Ninety years after it opened,\nthe harbour market has closed its doors.", rows[1].Script);
        Assert.Equal(("Rosa Iglesias, fishmonger", "Rosa Iglesias"), (rows[2].Speaker, rows[2].Title));
        Assert.Equal("Reactions", rows[3].Title);
        Assert.Equal("This is where the stalls were.", rows[4].Script);
        Assert.Equal("The council has promised a…", rows[5].Title);
        Assert.Equal("«No creemos nada.»", rows[6].Script);
    }

    [Theory]
    [InlineData("SOT - Rosa Iglesias: We leave.", SegmentKind.Soundbite, "Rosa Iglesias")]
    [InlineData("STAND-UP (Ana Ruiz): Behind me.", SegmentKind.StandUp, "Ana Ruiz")]
    [InlineData("TOTAL, Alcalde: No hay dinero.", SegmentKind.Soundbite, "Alcalde")]
    [InlineData("[NAT SOUND]: Bells.", SegmentKind.NaturalSound, "")]
    [InlineData("V+C: The report.", SegmentKind.Tape, "")]
    [InlineData("Voice-over: Ninety years.", SegmentKind.VoiceOver, "")]
    public void Who_speaks_goes_next_to_the_mark(string text, SegmentKind kind, string who)
    {
        var row = Assert.Single(RundownText.Parse(text));
        Assert.Equal((kind, who, text[(text.IndexOf(": ") + 2)..]), (row.Kind, row.Speaker, row.Script));
    }

    [Fact]
    public void A_colon_in_a_sentence_is_not_a_mark()
    {
        var row = Assert.Single(RundownText.Parse("The mayor said it clearly: there is no money."));
        Assert.Equal((SegmentKind.VoiceOver, "The mayor said it clearly: there is no money."), (row.Kind, row.Script));
    }

    [Fact]
    public void A_script_that_was_copied_out_comes_back_the_same()
    {
        var project = new Project();
        foreach (var row in new[]
        {
            new RundownSegment { Kind = SegmentKind.Intro, Title = "Hello", Script = "Good evening." },
            new RundownSegment { Kind = SegmentKind.Block, Title = "The market" },
            new RundownSegment { Kind = SegmentKind.VoiceOver, Script = "Ninety years\nof history end today." },
            new RundownSegment { Kind = SegmentKind.Soundbite, Speaker = "Rosa Iglesias", Script = "We have nowhere to go." },
            new RundownSegment { Kind = SegmentKind.VoiceOver, Script = "Never broadcast.", IsFloated = true },
            new RundownSegment { Kind = SegmentKind.Closing, Script = "From the harbour, Ana Ruiz." }
        })
            project.Rundown.Add(row);

        var back = RundownText.Parse(RundownText.Write(project));
        var kept = project.Rundown.Where(r => !r.IsFloated).ToList();
        Assert.Equal(kept.Select(r => (r.Kind, r.Speaker, r.Script)), back.Select(r => (r.Kind, r.Speaker, r.Script)));
        Assert.Equal("The market", back[1].Title);
    }

    [Fact]
    public void Text_without_anything_in_it_gives_nothing()
    {
        Assert.Empty(RundownText.Parse(""));
        Assert.Empty(RundownText.Parse(" \r\n\r\n\t"));
        Assert.Equal("", RundownText.Write(new Project()));
    }

    [Theory]
    [InlineData("“We leave tomorrow.”", true)]
    [InlineData("\"We leave tomorrow\".", true)]
    [InlineData("“We leave tomorrow. And we have nowhere to go.", true)]
    [InlineData("«Nos vamos mañana»", true)]
    [InlineData("“We leave tomorrow,” says Rosa.", false)]
    [InlineData("“We leave,” says Rosa, “and we have nowhere to go.”", false)]
    [InlineData("Rosa says they leave “tomorrow”", false)]
    [InlineData("“”", false)]
    public void Only_words_that_are_nothing_but_a_quote_are_a_soundbite(string text, bool isBite) =>
        Assert.Equal(isBite ? SegmentKind.Soundbite : SegmentKind.VoiceOver, Assert.Single(RundownText.Parse(text)).Kind);

    [Theory]
    [InlineData("Good evening.\n\nVO: The market closes.", true)]
    [InlineData("BLOCK 1\nGood evening.", true)]
    [InlineData("STAND-UP\n\nBehind me…", true)]
    [InlineData("Good evening. This is what we know: the market closes.\nToday: rain.", false)]
    [InlineData("", false)]
    public void A_script_is_told_from_a_text(string text, bool isScript) => Assert.Equal(isScript, RundownText.HasMarks(text));
}
