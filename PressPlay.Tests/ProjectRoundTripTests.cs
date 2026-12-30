using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using System.Windows.Media;
using PressPlay.Effects;
using PressPlay.Models;
using PressPlay.Serialization;

namespace PressPlay.Tests;

/// <summary>Fills in every property of every class that belongs to a project.</summary>
internal static class Sample
{
    public static readonly Type[] ModelTypes =
    {
        typeof(Project), typeof(Track), typeof(TrackItem), typeof(AudioTrackItem), typeof(GraphicTrackItem), typeof(CaptionTrackItem),
        typeof(ProjectClip), typeof(MediaInfo), typeof(Marker), typeof(RundownSegment), typeof(StoryInfo), typeof(BrandKit), typeof(CaptionStyle),
        typeof(AudioMix), typeof(Keyframe), typeof(KeyframeCurve), typeof(ColorCorrectionEffect), typeof(ChromaKeyEffect), typeof(IdentityMaskEffect),
        typeof(TitleDesign), typeof(TitleLayer)
    };

    /// <summary>Public properties that can be written, which is what "part of the project" means here.</summary>
    public static IEnumerable<PropertyInfo> Settable(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.SetMethod is { IsPublic: true });

    public static bool IsIgnored(PropertyInfo p) => p.IsDefined(typeof(JsonIgnoreAttribute));

    private static int _counter;

    public static T Fill<T>(T target) where T : notnull
    {
        foreach (var property in Settable(target.GetType()).Where(p => !IsIgnored(p)))
            property.SetValue(target, Different(property, property.GetValue(target)));
        return target;
    }

    private static object? Different(PropertyInfo property, object? current)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        int n = ++_counter;
        if (type == typeof(bool)) return current is not true;
        if (type == typeof(int)) return property.Name == nameof(Project.FormatVersion) ? current : 100 + n;
        if (type == typeof(long)) return 1_000_000_000_000L + n;
        if (type == typeof(double)) return 0.125 * n + 0.0625;
        if (type == typeof(string)) return $"{property.Name} {n} ñ “漢字” <&\"'>\n2";
        if (type == typeof(Guid)) return Guid.NewGuid();
        if (type == typeof(Color)) return Color.FromArgb((byte)(200 + n % 50), (byte)n, (byte)(n * 7), (byte)(n * 13));
        if (type == typeof(DateTime)) return new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc).AddMinutes(n);
        if (type.IsEnum) return Enum.GetValues(type).Cast<object>().Last(v => !v.Equals(current));
        if (type == typeof(KeyframeCurve)) return Curve();
        if (type == typeof(List<Keyframe>)) return Curve().Keys;
        if (type == typeof(Dictionary<string, KeyframeCurve>)) return new Dictionary<string, KeyframeCurve> { ["ScaleX"] = Curve(), ["Opacity"] = Curve() };
        if (type == typeof(List<MaskSample>)) return new List<MaskSample> { new(3, 0.1, 0.2, 0.3, 0.4), new(4, 0.11, 0.21, 0.31, 0.41) };
        if (type == typeof(ObservableCollection<EffectBase>)) return new ObservableCollection<EffectBase> { Fill(new ChromaKeyEffect()), Fill(new ColorCorrectionEffect()), Fill(new IdentityMaskEffect()) };
        if (type == typeof(ObservableCollection<TrackItemBase>)) return new ObservableCollection<TrackItemBase> { Fill(new TrackItem()), Fill(new GraphicTrackItem()), Fill(new AudioTrackItem()), Fill(new CaptionTrackItem()) };
        if (type == typeof(ObservableCollection<Track>)) return new ObservableCollection<Track> { Fill(new Track()) };
        if (type == typeof(ObservableCollection<ProjectClip>)) return new ObservableCollection<ProjectClip> { Fill(new ProjectClip()) };
        if (type == typeof(ObservableCollection<Marker>)) return new ObservableCollection<Marker> { Fill(new Marker()) };
        if (type == typeof(ObservableCollection<RundownSegment>)) return new ObservableCollection<RundownSegment> { Fill(new RundownSegment()) };
        if (type == typeof(List<TitleLayer>)) return new List<TitleLayer> { Fill(new TitleLayer()), Fill(new TitleLayer()) };
        if (ModelTypes.Contains(type)) return Fill(Activator.CreateInstance(type)!);
        throw new NotSupportedException($"Tell this test how to fill in {property.DeclaringType!.Name}.{property.Name} ({type}).");
    }

    private static KeyframeCurve Curve() => new(new[] { Fill(new Keyframe()), Fill(new Keyframe()) });
}

public class ProjectRoundTripTests
{
    /// <summary>
    /// Properties that are deliberately not saved. Anything else marked as ignored is a bug: that is how a
    /// chroma key or a volume setting gets lost without anybody noticing.
    /// </summary>
    private static readonly HashSet<string> NotSaved = new()
    {
        "TrackItemBase.IsSelected", "Keyframe.IsSelected", "ChromaKeyEffect.ShowMatte", "ChromaKeyEffect.IsSuspended",
        "ProjectClip.Status", "ProjectClip.StatusText", "ProjectClip.Thumbnail", "ProjectClip.ProxyPath", "ProjectClip.UseCount"
    };

    [Fact]
    public void Nothing_is_left_out_of_the_file_by_accident()
    {
        var ignored = Sample.ModelTypes.SelectMany(Sample.Settable).Where(Sample.IsIgnored).Select(p => $"{p.DeclaringType!.Name}.{p.Name}").Distinct();
        Assert.Equal(NotSaved.Order(), ignored.Order());
    }

    [Fact]
    public void Every_property_survives_saving_and_loading()
    {
        var original = Sample.Fill(new Project());
        var json = ProjectJson.ToBytes(original);
        var copy = ProjectJson.Parse(json);

        Assert.Equal(Encoding.UTF8.GetString(json), Encoding.UTF8.GetString(ProjectJson.ToBytes(copy)));
        CompareObjects(original, copy, "Project");
    }

    private static void CompareObjects(object? a, object? b, string path)
    {
        if (a is null || b is null)
        {
            Assert.True(Equals(a, b), $"{path}: {a} became {b}");
            return;
        }
        Assert.Equal(a.GetType(), b.GetType());

        if (a is System.Collections.IDictionary da && b is System.Collections.IDictionary db)
        {
            Assert.Equal(da.Count, db.Count);
            foreach (var key in da.Keys)
                CompareObjects(da[key], db[key], $"{path}[{key}]");
        }
        else if (a is System.Collections.IList la && b is System.Collections.IList lb)
        {
            Assert.True(la.Count == lb.Count, $"{path}: {la.Count} elements became {lb.Count}");
            for (int i = 0; i < la.Count; i++)
                CompareObjects(la[i], lb[i], $"{path}[{i}]");
        }
        else if (Sample.ModelTypes.Contains(a.GetType()))
        {
            foreach (var p in Sample.Settable(a.GetType()).Where(p => !Sample.IsIgnored(p)))
                CompareObjects(p.GetValue(a), p.GetValue(b), $"{path}.{p.Name}");
        }
        else
        {
            Assert.True(Equals(a, b), $"{path}: {a} became {b}");
        }
    }

    [Fact]
    public void Chroma_key_survives_the_real_file()
    {
        var project = Project.CreateDefault();
        project.Clips.Add(new ProjectClip(@"C:\footage\studio.mp4") { Id = "c1" });
        var item = new TrackItem { ClipId = "c1", Length = 50 };
        item.Effects.Add(new ChromaKeyEffect { KeyColor = Color.FromRgb(12, 200, 34), Tolerance = 0.42, Softness = 0.13, SpillSuppression = 0.77, EdgeShrink = 0.31, IsEnabled = false });
        project.Tracks[1].Items.Add(item);

        var path = Path.Combine(Path.GetTempPath(), $"pressplay-{Guid.NewGuid():N}.ppproj");
        try
        {
            ProjectSerializer.Save(project, path);
            Assert.True(ProjectCodec.IsContainer(File.ReadAllBytes(path)));
            var loaded = ProjectSerializer.Load(path).Project;
            var key = Assert.IsType<TrackItem>(loaded.Tracks[1].Items[0]).Effect<ChromaKeyEffect>();
            Assert.NotNull(key);
            Assert.Equal(Color.FromRgb(12, 200, 34), key.KeyColor);
            Assert.Equal((0.42, 0.13, 0.77, 0.31), (key.Tolerance, key.Softness, key.SpillSuppression, key.EdgeShrink));
            Assert.False(key.IsEnabled);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Duplicating_an_item_copies_everything_but_its_identity()
    {
        var original = Sample.Fill(new TrackItem());
        var copy = Assert.IsType<TrackItem>(original.Duplicate());
        Assert.NotEqual(original.InstanceId, copy.InstanceId);
        copy.InstanceId = original.InstanceId;
        CompareObjects(original, copy, "TrackItem");

        // And really is a copy: changing it must not touch the original.
        copy.Effect<ChromaKeyEffect>()!.Tolerance = 0.987;
        copy.Keyframes["Opacity"].Keys[0].Value = 0.987;
        Assert.NotEqual(0.987, original.Effect<ChromaKeyEffect>()!.Tolerance);
        Assert.NotEqual(0.987, original.Keyframes["Opacity"].Keys[0].Value);
    }

    [Fact]
    public void Snapshots_are_isolated_from_later_edits()
    {
        var item = Sample.Fill(new TrackItem());
        var snapshot = (TrackItem)item.Snapshot();
        double before = snapshot.Keyframes["ScaleX"].Keys[0].Value;
        item.Keyframes["ScaleX"].Keys[0].Value += 1;
        item.Effect<IdentityMaskEffect>()!.Track.Clear();
        item.Effects.RemoveAt(0);
        item.Position += 5;

        Assert.Equal(before, snapshot.Keyframes["ScaleX"].Keys[0].Value);
        Assert.Equal(2, snapshot.Effect<IdentityMaskEffect>()!.Track.Count);
        Assert.Equal(3, snapshot.Effects.Count);
        Assert.NotEqual(item.Position, snapshot.Position);
    }

    [Fact]
    public void Unknown_items_and_effects_do_not_stop_a_project_from_opening()
    {
        var project = Project.CreateDefault();
        project.Tracks[1].Items.Add(new TrackItem { FileName = "keep.mp4", Effects = { new ColorCorrectionEffect { Brightness = 5 } } });
        project.Tracks[1].Items.Add(new TrackItem { FileName = "lose.mp4", Position = 10 });
        var json = Encoding.UTF8.GetString(ProjectJson.ToBytes(project));
        int second = json.LastIndexOf("\"$type\":\"clip\"", StringComparison.Ordinal);
        json = json[..second] + "\"$type\":\"hologram\"" + json[(second + "\"$type\":\"clip\"".Length)..];

        var loaded = ProjectSerializer.Deserialize(Encoding.UTF8.GetBytes(json));
        Assert.Single(loaded.Warnings);
        Assert.Contains("hologram", loaded.Warnings[0]);
        Assert.Equal("keep.mp4", ((TrackItem)Assert.Single(loaded.Project.Tracks[1].Items)).FileName);
    }

    [Fact]
    public void Impossible_values_are_repaired()
    {
        var project = Project.CreateDefault();
        project.Fps = double.NaN;
        project.Width = 0;
        var id = Guid.NewGuid();
        project.Tracks[1].Items.Add(new TrackItem { InstanceId = id, Length = -4, Position = -9 });
        project.Tracks[1].Items.Add(new TrackItem { InstanceId = id, Start = double.PositiveInfinity });
        project.Tracks[2].Items.Add(new CaptionTrackItem());

        var loaded = ProjectSerializer.Deserialize(ProjectSerializer.Serialize(project)).Project;
        Assert.Equal(25, loaded.Fps);
        Assert.True(loaded.Width >= 16);
        Assert.All(loaded.AllItems, i => Assert.True(i.Length >= 1 && i.Position >= 0 && double.IsFinite(i.Start)));
        Assert.Equal(2, loaded.AllItems.Select(i => i.InstanceId).Distinct().Count());
        Assert.Empty(loaded.Tracks[2].Items);
    }

    [Fact]
    public void Media_is_found_again_when_the_folder_moves()
    {
        var root = Directory.CreateTempSubdirectory("pressplay-");
        try
        {
            var before = Directory.CreateDirectory(Path.Combine(root.FullName, "before"));
            var media = Path.Combine(before.FullName, "Footage", "clip.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(media)!);
            File.WriteAllText(media, "x");
            var project = Project.CreateDefault();
            project.Clips.Add(new ProjectClip(media));
            project.Clips.Add(new ProjectClip(@"Z:\gone\missing.mp4"));
            ProjectSerializer.Save(project, Path.Combine(before.FullName, "story.ppproj"));

            var after = Path.Combine(root.FullName, "after");
            Directory.Move(before.FullName, after);
            var loaded = ProjectSerializer.Load(Path.Combine(after, "story.ppproj")).Project;

            Assert.Equal(Path.Combine(after, "Footage", "clip.mp4"), loaded.Clips[0].FilePath);
            Assert.Equal(MediaStatus.Ready, loaded.Clips[0].Status);
            Assert.Equal(MediaStatus.Offline, loaded.Clips[1].Status);
            Assert.Equal("story", loaded.Name);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void Thumbnails_travel_with_the_project()
    {
        var thumbnails = new Dictionary<string, byte[]> { ["a"] = new byte[] { 1, 2, 3 }, ["b"] = Array.Empty<byte>() };
        var loaded = ProjectSerializer.Deserialize(ProjectSerializer.Serialize(Project.CreateDefault(), thumbnails));
        Assert.Equal(thumbnails["a"], loaded.Thumbnails["a"]);
        Assert.Empty(loaded.Thumbnails["b"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("[1,2]")]
    [InlineData("{")]
    public void Other_files_are_refused_with_a_clear_message(string content) =>
        Assert.Throws<InvalidDataException>(() => ProjectSerializer.Deserialize(Encoding.UTF8.GetBytes(content)));
}
