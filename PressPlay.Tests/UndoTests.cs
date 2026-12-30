using System.Text;
using PressPlay.Effects;
using PressPlay.Models;
using PressPlay.Serialization;
using PressPlay.Undo;

namespace PressPlay.Tests;

public class UndoTests
{
    private static (Project, UndoEngine) Start()
    {
        var project = Project.CreateDefault();
        project.Tracks[1].Items.Add(new TrackItem { FileName = "a.mp4", Length = 100 });
        var undo = new UndoEngine();
        undo.Attach(project, isSaved: true);
        return (project, undo);
    }

    private static string State(Project p) => Encoding.UTF8.GetString(ProjectJson.ToContentBytes(p));

    [Fact]
    public void Steps_go_back_and_forth_in_order()
    {
        var (project, undo) = Start();
        var states = new List<string> { State(project) };
        var item = (TrackItem)project.Tracks[1].Items[0];

        item.Position = 50;
        undo.Record("Move");
        states.Add(State(project));
        item.Effects.Add(new ChromaKeyEffect { Tolerance = 0.3 });
        undo.Record("Add chroma key");
        states.Add(State(project));
        project.AddTrack(TimelineTrackType.Video, TrackRole.Picture);
        project.Markers.Add(new Marker { Frame = 9, Text = "Check" });
        undo.Record("Add track");
        states.Add(State(project));

        Assert.Equal("Add track", undo.UndoName);
        for (int i = 2; i >= 0; i--)
        {
            undo.Undo();
            Assert.Equal(states[i], State(project));
        }
        Assert.False(undo.CanUndo);
        for (int i = 1; i <= 3; i++)
        {
            undo.Redo();
            Assert.Equal(states[i], State(project));
        }
        Assert.False(undo.CanRedo);
    }

    [Fact]
    public void Objects_survive_so_the_selection_does_too()
    {
        var (project, undo) = Start();
        var item = (TrackItem)project.Tracks[1].Items[0];
        item.IsSelected = true;
        item.Volume = 0.5;
        undo.Record("Volume");
        undo.Undo();
        Assert.Same(item, project.Tracks[1].Items[0]);
        Assert.Equal(1, item.Volume);
        Assert.True(item.IsSelected);
    }

    [Fact]
    public void A_deleted_clip_comes_back_with_its_effects()
    {
        var (project, undo) = Start();
        var item = (TrackItem)project.Tracks[1].Items[0];
        item.Effects.Add(new ColorCorrectionEffect { Brightness = 12 });
        undo.Record("Colour");
        project.Tracks[1].Items.Clear();
        undo.Record("Delete");
        undo.Undo();
        var back = (TrackItem)Assert.Single(project.Tracks[1].Items);
        Assert.Equal(item.InstanceId, back.InstanceId);
        Assert.Equal(12, back.Effect<ColorCorrectionEffect>()!.Brightness);
    }

    [Fact]
    public void Doing_nothing_records_nothing()
    {
        var (project, undo) = Start();
        Assert.False(undo.Record("Click"));
        project.Playhead = 500;
        project.PixelsPerSecond = 99;
        Assert.False(undo.Record("Scroll"));
        Assert.False(undo.CanUndo);
        Assert.False(undo.IsModified);
    }

    [Fact]
    public void A_new_step_discards_what_had_been_undone()
    {
        var (project, undo) = Start();
        project.Name = "one";
        undo.Record("One");
        undo.Undo();
        project.Name = "two";
        undo.Record("Two");
        Assert.False(undo.CanRedo);
        undo.Undo();
        Assert.Equal("Untitled", project.Name);
    }

    [Fact]
    public void Knows_when_there_is_something_to_save()
    {
        var (project, undo) = Start();
        project.Name = "changed";
        undo.Record("Rename");
        Assert.True(undo.IsModified);
        undo.Undo();
        Assert.False(undo.IsModified);
        undo.Redo();
        undo.MarkSaved();
        Assert.False(undo.IsModified);
        undo.Undo();
        Assert.True(undo.IsModified);
    }

    [Fact]
    public void An_aborted_drag_leaves_no_trace()
    {
        var (project, undo) = Start();
        project.Tracks[1].Items[0].Position = 77;
        project.Tracks[1].Items.Add(new TrackItem { Position = 300 });
        undo.Revert();
        Assert.Equal(0, Assert.Single(project.Tracks[1].Items).Position);
        Assert.False(undo.CanUndo);
    }

    [Fact]
    public void Everything_in_a_project_can_be_undone()
    {
        var project = Sample.Fill(new Project());
        var undo = new UndoEngine();
        undo.Attach(project, isSaved: false);
        var before = State(project);
        Sample.Fill(project);
        undo.Record("Everything");
        undo.Undo();
        Assert.Equal(before, State(project));
    }
}
