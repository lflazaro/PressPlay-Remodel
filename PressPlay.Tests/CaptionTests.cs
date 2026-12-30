using PressPlay.Captions;

namespace PressPlay.Tests;

public class CaptionTests
{
    private const string Script = "The old harbour market closed its doors this morning, after ninety years. Around two hundred traders have to leave before the end of the month. The council says that the building is not safe, and that repairing it would cost more than twelve million euros. Nobody has told them where to go.";

    [Fact]
    public void A_text_is_divided_into_captions_that_fit()
    {
        var pieces = CaptionRules.Divide(Script);
        Assert.True(pieces.Count >= 4);
        Assert.All(pieces, p => Assert.All(p.Split('\n'), l => Assert.InRange(l.Length, 1, CaptionRules.LineLength + 8)));
        Assert.All(pieces, p => Assert.InRange(p.Split('\n').Length, 1, CaptionRules.Lines));
        Assert.Equal(Script, string.Join(' ', pieces.Select(p => p.Replace('\n', ' '))));
    }

    [Fact]
    public void Lines_are_balanced_and_figures_stay_whole()
    {
        Assert.Equal("Short enough.", CaptionRules.Balance("Short   enough."));
        var lines = CaptionRules.Balance("Repairing the building would cost 12.5 million euros").Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.InRange(Math.Abs(lines[0].Length - lines[1].Length), 0, 12);
        Assert.Single(CaptionRules.Divide("It costs 12.5 million."));
        Assert.Empty(CaptionRules.Divide("  \n "));
    }

    [Theory]
    [InlineData("Yes.", 1)]
    [InlineData("Seventeen letters", 1)]
    [InlineData("Thirty-four letters, more or less.", 2)]
    public void Time_to_read(string text, double seconds) => Assert.Equal(seconds, CaptionRules.SecondsFor(text), 1);

    [Fact]
    public void What_is_hard_to_read_is_said()
    {
        Assert.False(CaptionRules.Describe("Around two hundred traders have to leave.", 3).IsProblem);
        Assert.True(CaptionRules.Describe("Around two hundred traders have to leave.", 1.2).IsProblem);
        Assert.True(CaptionRules.Describe("Yes.", 0.4).IsProblem);
        Assert.True(CaptionRules.Describe(new string('a', 100), 7).IsProblem);
        Assert.False(CaptionRules.Describe("", 1).IsProblem);
    }

    [Fact]
    public void Captions_change_in_the_pauses_of_the_voice()
    {
        // Four sentences with a breath after each, spoken at some 15 letters per second.
        var sentences = new[] { "The market closes its doors today.", "Two hundred traders have to go.", "The council says it is not safe.", "Nobody has told them where to go." };
        var speech = new List<(double From, double To)>();
        double at = 0.5;
        foreach (var sentence in sentences)
        {
            speech.Add((at, at + sentence.Length / 15.0));
            at += sentence.Length / 15.0 + 0.4;
        }
        var captions = ScriptAligner.Align(string.Join(' ', sentences), speech);
        Assert.Equal(sentences, captions.Select(c => c.Text.Replace('\n', ' ')));
        for (int i = 0; i < captions.Count; i++)
        {
            Assert.Equal(speech[i].From, captions[i].Start, 2);
            Assert.True(captions[i].End >= speech[i].To, "gone before the last word");
            Assert.True(i == captions.Count - 1 || captions[i].End <= captions[i + 1].Start, "two at once");
        }
    }

    [Fact]
    public void A_quick_sentence_stays_until_it_can_be_read_if_there_is_room()
    {
        // 48 letters in 1.2 seconds, and then two seconds of silence.
        var captions = ScriptAligner.Align("Around two hundred traders will have to be gone. By the end of this month.", new[] { (1.0, 2.2), (4.2, 5.4) });
        Assert.Equal(2, captions.Count);
        Assert.InRange(captions[0].End - captions[0].Start, 2.6, 3.0);
        Assert.True(captions[0].End <= captions[1].Start);
    }

    [Fact]
    public void Without_text_or_without_voice_there_are_no_captions()
    {
        Assert.Empty(ScriptAligner.Align("", new[] { (0.0, 3.0) }));
        Assert.Empty(ScriptAligner.Align(Script, Array.Empty<(double, double)>()));
    }
}
