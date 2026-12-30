using PressPlay.Editing;
using PressPlay.Models;

namespace PressPlay.Tests;

public class OutlineEditorTests
{
    private readonly Project _project = new() { Fps = 25 };
    private readonly OutlineEditor _outline;

    /// <summary>a, [1, b, c], [2, d], [3, e, f]</summary>
    public OutlineEditorTests()
    {
        _outline = new OutlineEditor(_project);
        foreach (var name in new[] { "a", "[1", "b", "c", "[2", "d", "[3", "e", "f" })
            _project.Rundown.Add(new RundownSegment { Kind = name[0] == '[' ? SegmentKind.Block : SegmentKind.VoiceOver, Title = name.Trim('['), PlannedSeconds = name[0] == '[' ? 0 : 10 });
    }

    private RundownSegment this[string name] => _project.Rundown.First(r => r.Title == name);
    private RundownSegment[] These(string names) => names.Select(n => this[n.ToString()]).ToArray();
    private string Order => string.Concat(_project.Rundown.Select(r => r.Title));

    [Fact]
    public void A_block_holds_what_is_under_it()
    {
        Assert.Equal(These("bc"), _outline.HeldBy(this["1"]));
        Assert.Equal(These("ef"), _outline.HeldBy(this["3"]));
        Assert.Empty(_outline.HeldBy(this["b"]));
        Assert.Equal(These("a1bc"), _outline.Whole(These("1a")));
    }

    [Theory]
    [InlineData("b", 4, "a1cb2d3ef")]
    [InlineData("b", 0, "ba1c2d3ef")]
    [InlineData("af", 5, "1bc2afd3e")]
    [InlineData("b", 9, "a1c2d3efb")]
    public void Rows_go_where_they_are_dropped(string rows, int at, string expected)
    {
        Assert.True(_outline.Move(These(rows), at));
        Assert.Equal(expected, Order);
    }

    [Theory]
    [InlineData("1", 9, "a2d3ef1bc")]
    [InlineData("3", 0, "3efa1bc2d")]
    // Dropped in the middle of another block, it goes to the nearest edge.
    [InlineData("1", 7, "a2d1bc3ef")]
    [InlineData("1", 8, "a2d3ef1bc")]
    public void Blocks_travel_whole_and_never_split_another(string rows, int at, string expected)
    {
        Assert.True(_outline.Move(These(rows), at));
        Assert.Equal(expected, Order);
    }

    [Fact]
    public void Dropping_rows_where_they_were_changes_nothing()
    {
        Assert.False(_outline.Move(These("b"), 2));
        Assert.False(_outline.Move(These("b"), 3));
        Assert.False(_outline.Move(These("2"), 4));
        Assert.Equal("a1bc2d3ef", Order);
    }

    [Theory]
    [InlineData("b", true, "a1cb2d3ef")]
    [InlineData("c", true, "a1b2cd3ef")]
    [InlineData("b", false, "ab1c2d3ef")]
    [InlineData("2", true, "a1bc3ef2d")]
    [InlineData("2", false, "a2d1bc3ef")]
    [InlineData("1", false, "1bca2d3ef")]
    [InlineData("bc", false, "abc12d3ef")]
    public void One_place_up_or_down(string rows, bool down, string expected)
    {
        Assert.True(_outline.Nudge(These(rows), down));
        Assert.Equal(expected, Order);
    }

    [Fact]
    public void Nothing_goes_past_the_ends()
    {
        Assert.False(_outline.Nudge(These("a"), false));
        Assert.False(_outline.Nudge(These("f"), true));
        Assert.False(_outline.Nudge(These("3"), true));
        Assert.False(_outline.Nudge(Array.Empty<RundownSegment>(), true));
        Assert.Equal("a1bc2d3ef", Order);
    }

    [Fact]
    public void Copies_of_a_block_go_after_it_and_are_other_rows()
    {
        this["b"].Status = SegmentStatus.Approved;
        OutlineEditor.Place(this["b"], 0, 250);
        var copies = _outline.Duplicate(These("1"));
        Assert.Equal("a1bc1bc2d3ef", Order);
        Assert.Equal(3, copies.Count);
        Assert.Equal((SegmentStatus.ToDo, false), (copies[1].Status, copies[1].IsPlaced));
        Assert.Equal(_project.Rundown.Count, _project.Rundown.Select(r => r.Id).Distinct().Count());
        _outline.Remove(copies);
        Assert.Equal("a1bc2d3ef", Order);
    }

    [Fact]
    public void New_rows_are_of_the_kind_that_usually_comes_next()
    {
        Assert.Equal(SegmentKind.VoiceOver, _outline.KindAfter(null));
        Assert.Equal(SegmentKind.Soundbite, _outline.KindAfter(this["b"]));
        Assert.Equal(SegmentKind.VoiceOver, _outline.KindAfter(new RundownSegment { Kind = SegmentKind.Soundbite }));
        Assert.Equal(SegmentKind.VoiceOver, _outline.KindAfter(this["1"]));
        this["b"].Kind = SegmentKind.Studio;
        Assert.Equal((SegmentKind.Tape, SegmentKind.Studio), (_outline.KindAfter(this["b"]), _outline.KindAfter(this["1"])));

        _outline.Add(SegmentKind.Live, this["c"]).Title = "x";
        _outline.Add(SegmentKind.Live, this["a"], before: true).Title = "y";
        _outline.Add(SegmentKind.Live, null).Title = "z";
        Assert.Equal("ya1bcx2d3efz", Order);
    }

    [Fact]
    public void Laid_out_on_the_ruler_one_after_another()
    {
        this["c"].IsFloated = true;
        this["a"].Kind = SegmentKind.Intro;
        _outline.LayOut();
        Assert.Equal(new (int?, int?)[] { (null, null), (null, null), (0, 250), (null, null), (null, null), (250, 500), (null, null), (500, 750), (750, 1000) }, _project.Rundown.Select(r => (r.StartFrame, r.EndFrame)));
        Assert.Same(this["d"], _outline.At(250));
        Assert.Same(this["f"], _outline.At(999));
        Assert.Null(_outline.At(1000));
    }

    [Fact]
    public void Placing_a_row_marks_it_as_edited_unless_it_was_further_along()
    {
        OutlineEditor.Place(this["b"], 10, 60);
        Assert.Equal((SegmentStatus.Edited, 50), (this["b"].Status, this["b"].PlacedLength));
        this["c"].Status = SegmentStatus.Approved;
        OutlineEditor.Place(this["c"], 60, 90);
        Assert.Equal(SegmentStatus.Approved, this["c"].Status);
        OutlineEditor.Unplace(this["b"]);
        Assert.False(this["b"].IsPlaced);
    }
}
