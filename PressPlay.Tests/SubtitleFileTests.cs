using System.Text;
using PressPlay.Captions;

namespace PressPlay.Tests;

public class SubtitleFileTests
{
    [Fact]
    public void Srt_round_trip()
    {
        var list = new List<Subtitle> { new(0.5, 2.25, "Buenas noches.\nEsto es <importante>"), new(3661.04, 3663, "¿Sí?") };
        Assert.Equal(list, SubtitleFile.Parse(SubtitleFile.ToSrt(list).Replace("<importante>", "&lt;importante&gt;")));
        Assert.Contains("01:01:01,040 --> 01:01:03,000", SubtitleFile.ToSrt(list));
    }

    [Fact]
    public void Vtt_round_trip()
    {
        var list = new List<Subtitle> { new(0.5, 2.25, "Tom & Jerry\n<b> isn't a tag here"), new(5, 6, "End") };
        Assert.Equal(list, SubtitleFile.Parse(SubtitleFile.ToVtt(list)));
    }

    [Fact]
    public void Forgives_real_world_files()
    {
        const string messy = "WEBVTT - made by somebody\n\nNOTE a comment\n\nintro\n00:01.000 --> 00:02.500 align:start position:10%\n<v Ana><i>Hola</i> a todos\n\n2\n1:00:00,5 --> 1:00:01,5\n{\\an8}Arriba\n3\n00:00:03,000 --> 00:00:02,000\nEnds before it starts\n";
        var list = SubtitleFile.Parse(messy);
        Assert.Equal(2, list.Count);
        Assert.Equal(new Subtitle(1, 2.5, "Hola a todos"), list[0]);
        Assert.Equal(3600.005, list[1].Start, 3);
        Assert.StartsWith("Arriba", list[1].Text);
    }

    [Fact]
    public void Reads_files_saved_with_old_encodings()
    {
        Assert.Equal("mañana", SubtitleFile.Decode(Encoding.Latin1.GetBytes("mañana")));
        Assert.Equal("mañana", SubtitleFile.Decode(Encoding.UTF8.GetBytes("\uFEFFmañana")));
        Assert.Equal("mañana", SubtitleFile.Decode(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("mañana")).ToArray()));
    }
}
