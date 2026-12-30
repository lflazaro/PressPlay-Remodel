using System.IO;
using System.Text;
using System.Windows.Media;
using PressPlay.Effects;
using PressPlay.Models;
using PressPlay.Serialization;

namespace PressPlay.Tests;

/// <summary>Projects saved by PressPlay 0.x have to keep opening.</summary>
public class LegacyProjectTests
{
    /// <summary>The structure 0.x wrote, including "$id" values that repeat.</summary>
    private const string Json = """
    {
      "$id": "1",
      "Id": "legacy-project",
      "FPS": 25,
      "ProjectWidth": 1280,
      "ProjectHeight": 720,
      "MagnetEnabled": false,
      "NeedlePositionTime": { "$id": "2", "TotalFrames": 42, "FPS": 25 },
      "Clips": { "$id": "3", "$values": [
        { "$id": "1", "Id": "clip-a", "FilePath": "C:\\old\\interview.mp4", "ItemType": "Video", "HasAudio": true, "Width": 1920, "Height": 1080,
          "Length": { "$id": "2", "TotalFrames": 300, "FPS": 30 }, "Thumbnail": "/9j/4AAQ",
          "Effects": { "$id": "4", "$values": [
            { "$id": "5", "Type": "Chroma Key", "Enabled": true, "Tolerance": 0.42, "KeyColor": { "$id": "6", "A": 255, "R": 12, "G": 200, "B": 34 } },
            { "$id": "7", "Type": "Color Correction", "Enabled": true, "Brightness": 0, "Contrast": 1, "Gamma": 1, "Saturation": 1, "TintColor": { "A": 255, "R": 255, "G": 255, "B": 255 } }
          ] } },
        { "$id": "8", "Id": "clip-b", "FilePath": "C:\\old\\vertical.mp4", "ItemType": "Video", "Width": 1080, "Height": 1920, "Length": { "TotalFrames": 100, "FPS": 25 } }
      ] },
      "Tracks": { "$id": "9", "$values": [
        { "$id": "10", "Id": "6f9619ff-8b86-d011-b42d-00c04fc964ff", "Name": "Video 1", "Type": "Video", "Items": { "$id": "11", "$values": [
          { "$id": "12", "IsAudio": false, "InstanceId": "11111111-1111-1111-1111-111111111111", "FilePath": "C:\\old\\interview.mp4",
            "Position": { "TotalFrames": 100, "FPS": 25 }, "Start": { "TotalFrames": 25, "FPS": 25 }, "End": { "TotalFrames": 125, "FPS": 25 },
            "TranslateX": 100, "TranslateY": 0, "ScaleX": 2, "ScaleY": 2, "Rotation": 90, "Opacity": 0.8, "Volume": 0.5, "FadeInFrame": 5, "FadeOutFrame": 20, "FadeColor": "White",
            "Keyframes": { "Opacity": { "$values": [ { "Frame": 110, "Value": 0 }, { "Frame": 120, "Value": 1 } ] } } },
          { "$id": "13", "IsAudio": false, "InstanceId": "22222222-2222-2222-2222-222222222222", "FilePath": "C:\\old\\vertical.mp4",
            "Position": { "TotalFrames": 180, "FPS": 25 }, "Start": { "TotalFrames": 0, "FPS": 25 }, "End": { "TotalFrames": 50, "FPS": 25 }, "FadeInFrame": 20, "FadeOutFrame": 0 }
        ] } },
        { "$id": "14", "Name": "Audio 1", "Type": "Audio", "Items": { "$values": [
          { "IsAudio": true, "ClipId": "clip-a", "Position": { "TotalFrames": 100, "FPS": 25 }, "Start": { "TotalFrames": 25, "FPS": 25 }, "End": { "TotalFrames": 125, "FPS": 25 }, "Volume": 0.7 }
        ] } }
      ] },
      "StepOutlineEntries": { "$values": [
        { "Timecode": "00:00:00:00", "Description": "Intro" }, { "Timecode": "00:00:04:00", "Description": "Interview" }, { "Timecode": "", "Description": "Loose idea" }
      ] }
    }
    """;

    private static LoadedProject Load() => ProjectSerializer.Deserialize(Encoding.UTF8.GetBytes(Json));

    [Fact]
    public void Basic_settings_are_kept()
    {
        var loaded = Load();
        Assert.True(loaded.IsLegacy);
        Assert.Empty(loaded.Warnings);
        var p = loaded.Project;
        Assert.Equal(("legacy-project", 25d, 1280, 720, 42, false), (p.Id, p.Fps, p.Width, p.Height, p.Playhead, p.IsSnappingEnabled));
        Assert.False(p.Mix.IsDuckingEnabled);
        Assert.Equal(new[] { TimelineTrackType.Video, TimelineTrackType.Audio }, p.Tracks.Select(t => t.Type));
        Assert.Equal(10, p.Clips[0].Info.Duration, 3);
    }

    [Fact]
    public void Chroma_key_moves_from_the_file_to_the_clip()
    {
        var item = (TrackItem)Load().Project.Tracks[0].Items[0];
        var key = item.Effect<ChromaKeyEffect>()!;
        Assert.Equal(Color.FromRgb(12, 200, 34), key.KeyColor);
        Assert.Equal(0.62, key.Tolerance, 6);
        // The neutral colour correction that 0.x added to everything it touched is gone.
        Assert.Single(item.Effects);
    }

    [Fact]
    public void Clips_stay_where_they_were()
    {
        var p = Load().Project;
        var item = (TrackItem)p.Tracks[0].Items[0];
        Assert.Equal((100, 100, 25d, 0.5, FadeColor.White), (item.Position, item.Length, item.Start, item.Volume, item.FadeColor));
        Assert.Equal(Guid.Parse("11111111-1111-1111-1111-111111111111"), item.InstanceId);

        // Position used to be scaled and rotated along with the picture: (100,0) · 2, turned 90°, is (0,200).
        Assert.Equal(0, item.TranslateX, 6);
        Assert.Equal(200, item.TranslateY, 6);

        // Keyframes at timeline frames 110 and 120 are source frames 35 and 45.
        Assert.Equal(new[] { 35, 45 }, item.Keyframes["Opacity"].Keys.Select(k => k.Frame));
        Assert.Equal(0.5, item.Evaluate("Opacity", item.SourceFrameAt(115)), 6);

        var audio = Assert.IsType<AudioTrackItem>(p.Tracks[1].Items[0]);
        Assert.Equal(("clip-a", 100, 100, 0.7), (audio.ClipId, audio.Position, audio.Length, audio.Volume));
    }

    [Fact]
    public void A_crossfade_becomes_a_dissolve_without_the_dip()
    {
        var p = Load().Project;
        Assert.Equal(180, p.Tracks[0].Items[1].Position);
        Assert.Equal(200, p.Tracks[0].Items[0].EndPosition);
        Assert.Equal(0, p.Tracks[0].Items[0].FadeOutFrame);
        Assert.Equal(0, p.Tracks[0].Items[1].FadeInFrame);
        Assert.Equal(5, p.Tracks[0].Items[0].FadeInFrame);
    }

    [Fact]
    public void Distorted_media_keeps_its_look()
    {
        var p = Load().Project;
        Assert.Equal(FitMode.Fit, ((TrackItem)p.Tracks[0].Items[0]).FitMode);
        Assert.Equal(FitMode.Stretch, ((TrackItem)p.Tracks[0].Items[1]).FitMode);
    }

    [Fact]
    public void The_step_outline_becomes_the_rundown()
    {
        var rundown = Load().Project.Rundown;
        Assert.Equal(new[] { "Intro", "Interview", "Loose idea" }, rundown.Select(s => s.Title));
        Assert.Equal((0, 100), (rundown[0].StartFrame, rundown[0].EndFrame));
        Assert.Equal((100, 230), (rundown[1].StartFrame, rundown[1].EndFrame));
        Assert.False(rundown[2].IsPlaced);
    }

    [Fact]
    public void Saving_converts_to_the_compressed_format()
    {
        var bytes = ProjectSerializer.Serialize(Load().Project);
        Assert.True(ProjectCodec.IsContainer(bytes));
        var again = ProjectSerializer.Deserialize(bytes);
        Assert.False(again.IsLegacy);
        Assert.Equal(2, again.Project.Tracks[0].Items.Count);
    }

    /// <summary>
    /// Opens real 0.x projects if PRESSPLAY_LEGACY points at a folder with some. They aren't in the
    /// repository because they contain personal file paths.
    /// </summary>
    [Fact]
    public void Real_projects_open()
    {
        var folder = Environment.GetEnvironmentVariable("PRESSPLAY_LEGACY");
        if (string.IsNullOrEmpty(folder))
            return;
        var files = Directory.GetFiles(folder, "*.ppproj");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var loaded = ProjectSerializer.Load(file);
            Assert.True(loaded.IsLegacy);
            Assert.Empty(loaded.Warnings);
            Assert.NotEmpty(loaded.Project.Tracks);
            Assert.All(loaded.Project.AllItems.OfType<MediaTrackItem>(), i => Assert.NotNull(loaded.Project.ClipOf(i)));
            var converted = ProjectSerializer.Serialize(loaded.Project);
            Console.WriteLine($"{Path.GetFileName(file)}: {loaded.Project.Clips.Count} clips, {loaded.Project.AllItems.Count()} items, {new FileInfo(file).Length:N0} -> {converted.Length:N0} bytes");
        }
    }
}
