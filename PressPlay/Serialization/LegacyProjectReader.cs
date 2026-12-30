using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using PressPlay.Effects;
using PressPlay.Models;

namespace PressPlay.Serialization;

/// <summary>
/// Opens projects saved by PressPlay 0.x: indented JSON with reference metadata ("$id", "$values") whose
/// ids repeat inside nested objects, thumbnails embedded as Base64 and effects stored per media file.
/// </summary>
internal static class LegacyProjectReader
{
    public static bool IsLegacy(JsonObject root) => root["FormatVersion"] is null && (root["Tracks"] is not null || root["Clips"] is not null);

    public static Project Read(JsonObject root)
    {
        double fps = Number(root["FPS"], 25);
        var project = new Project
        {
            Fps = fps > 0 ? fps : 25,
            Width = Size(root["ProjectWidth"], 1920),
            Height = Size(root["ProjectHeight"], 1080),
            // Older versions had no ducking, so the mix must not change by itself.
            Mix = { IsDuckingEnabled = false }
        };
        if (Text(root["Id"]) is { Length: > 0 } id)
            project.Id = id;

        var effectsByClip = new Dictionary<string, List<JsonObject>>();
        foreach (var node in Items(root["Clips"]))
        {
            var clip = ReadClip(node);
            project.Clips.Add(clip);
            effectsByClip[clip.Id] = Items(node["Effects"]).ToList();
        }

        foreach (var node in Items(root["Tracks"]))
            project.Tracks.Add(ReadTrack(node, project, effectsByClip));

        ReadOutline(root, project);

        project.Playhead = Math.Max(0, Frames(root["NeedlePositionTime"], project.Fps));
        project.IsSnappingEnabled = Bool(root["MagnetEnabled"], true);
        return project;
    }

    private static ProjectClip ReadClip(JsonObject node)
    {
        var kind = Text(node["ItemType"]);
        bool isImage = kind == "Image", isAudio = kind == "Audio";
        double lengthFps = Number(node["Length"]?["FPS"], 25);
        double seconds = lengthFps > 0 ? Number(node["Length"]?["TotalFrames"], 0) / FrameRates.Exact(lengthFps) : 0;
        int width = Size(node["Width"], 0), height = Size(node["Height"], 0);

        var clip = new ProjectClip(Text(node["FilePath"]))
        {
            // Incomplete on purpose: a file size of zero tells the media service to analyse it again.
            Info = new MediaInfo
            {
                Duration = isImage ? 0 : seconds,
                IsImage = isImage,
                HasVideo = !isAudio,
                HasAudio = isAudio || (!isImage && Bool(node["HasAudio"], true)),
                CodedWidth = width,
                CodedHeight = height,
                Width = width,
                Height = height,
                Fps = isAudio ? 0 : lengthFps
            }
        };
        if (Text(node["Id"]) is { Length: > 0 } id)
            clip.Id = id;
        return clip;
    }

    private static Track ReadTrack(JsonObject node, Project project, Dictionary<string, List<JsonObject>> effectsByClip)
    {
        bool isAudio = Text(node["Type"]) == "Audio";
        var track = Track.Create(isAudio ? TimelineTrackType.Audio : TimelineTrackType.Video, isAudio ? TrackRole.Sync : TrackRole.Picture, Text(node["Name"]));
        if (Guid.TryParse(Text(node["Id"]), out var id))
            track.Id = id;

        foreach (var item in Items(node["Items"]))
            if (ReadItem(item, project, effectsByClip) is { } read && track.Accepts(read))
                track.Items.Add(read);

        // Cross-fades used to be a fade-out on top of a fade-in. The overlap itself is now the dissolve.
        var ordered = track.InOrder().ToList();
        for (int i = 1; i < ordered.Count; i++)
        {
            int overlap = ordered[i - 1].EndPosition - ordered[i].Position;
            if (overlap <= 0)
                continue;
            if (ordered[i - 1].FadeOutFrame <= overlap + 1) ordered[i - 1].FadeOutFrame = 0;
            if (ordered[i].FadeInFrame <= overlap + 1) ordered[i].FadeInFrame = 0;
        }

        return track;
    }

    private static TrackItemBase? ReadItem(JsonObject node, Project project, Dictionary<string, List<JsonObject>> effectsByClip)
    {
        var path = Text(node["FilePath"]);
        var clipId = Text(node["ClipId"]);
        var clip = project.FindClip(clipId) ?? project.Clips.FirstOrDefault(c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (clip is null && path.Length > 0)
        {
            // The media bin had lost the file but the timeline still used it.
            clip = new ProjectClip(path) { Info = new MediaInfo { HasVideo = true, Width = project.Width, Height = project.Height } };
            project.Clips.Add(clip);
        }
        if (clip is null)
            return null;

        // The oldest files had no IsAudio flag, only audio items carried a ClipId.
        bool isAudio = node["IsAudio"] is { } flag ? Bool(flag, false) : clipId.Length > 0;

        int position = Math.Max(0, Frames(node["Position"], project.Fps));
        int start = Math.Max(0, Frames(node["Start"], project.Fps));
        int length = Math.Max(1, Frames(node["End"], project.Fps) - start);

        MediaTrackItem item = isAudio
            ? new AudioTrackItem { FileName = clip.FileName }
            : ReadPicture(node, project, clip, position, start, effectsByClip.GetValueOrDefault(clip.Id));

        item.ClipId = clip.Id;
        item.Position = position;
        item.Start = start;
        item.Length = length;
        item.Volume = Math.Clamp(Number(node["Volume"], 1), 0, 4);
        item.FadeInFrame = Math.Clamp((int)Number(node["FadeInFrame"], 0), 0, length);
        item.FadeOutFrame = Math.Clamp((int)Number(node["FadeOutFrame"], 0), 0, length);
        if (Guid.TryParse(Text(node["InstanceId"]), out var id) && id != Guid.Empty)
            item.InstanceId = id;
        return item;
    }

    private static TrackItem ReadPicture(JsonObject node, Project project, ProjectClip clip, int position, int start, List<JsonObject>? clipEffects)
    {
        var item = new TrackItem
        {
            FileName = clip.FileName,
            IsImage = clip.Info.IsImage,
            // Everything used to be stretched to the frame. Only keep that where it is visible.
            FitMode = Math.Abs(clip.Info.AspectRatio - project.AspectRatio) > 0.02 * project.AspectRatio ? FitMode.Stretch : FitMode.Fit,
            TranslateX = Number(node["TranslateX"], 0),
            TranslateY = Number(node["TranslateY"], 0),
            ScaleX = Number(node["ScaleX"], 1),
            ScaleY = Number(node["ScaleY"], 1),
            Rotation = Number(node["Rotation"], 0),
            Opacity = Math.Clamp(Number(node["Opacity"], 1), 0, 1),
            FadeColor = Text(node["FadeColor"]) == "White" ? FadeColor.White : FadeColor.Black
        };

        if (Bool(node["KeyframesEnabled"], true) && node["Keyframes"] is JsonObject curves)
        {
            foreach (var property in Animatable.Properties)
            {
                // Keyframes were stored at absolute timeline positions; now they belong to the clip's material.
                var keys = Items(curves[property])
                    .Select(k => new Keyframe(start + (int)Number(k["Frame"], 0) - position, Number(k["Value"], 0)))
                    .ToList();
                if (keys.Count > 0)
                    item.Keyframes[property] = new KeyframeCurve(keys);
            }
        }

        ConvertTransformOrder(item);

        foreach (var effect in (clipEffects ?? new List<JsonObject>()).Concat(Items(node["Effects"])))
            AddEffect(item, effect);

        return item;
    }

    /// <summary>
    /// The position used to be applied before scale and rotation, so a rotated clip moved diagonally.
    /// It is now applied last; this rewrites the values so the picture stays where it was.
    /// </summary>
    private static void ConvertTransformOrder(TrackItem item)
    {
        bool plain = !item.IsAnimated(nameof(item.ScaleX)) && !item.IsAnimated(nameof(item.ScaleY)) && !item.IsAnimated(nameof(item.Rotation)) &&
                     item.ScaleX == 1 && item.ScaleY == 1 && item.Rotation == 0;
        if (plain)
            return;

        (double X, double Y) Convert(double frame)
        {
            double x = item.Evaluate(nameof(item.TranslateX), frame) * item.Evaluate(nameof(item.ScaleX), frame);
            double y = item.Evaluate(nameof(item.TranslateY), frame) * item.Evaluate(nameof(item.ScaleY), frame);
            double angle = item.Evaluate(nameof(item.Rotation), frame) * Math.PI / 180;
            return (x * Math.Cos(angle) - y * Math.Sin(angle), x * Math.Sin(angle) + y * Math.Cos(angle));
        }

        var frames = item.Keyframes.Where(c => c.Key != nameof(item.Opacity)).SelectMany(c => c.Value.Keys).Select(k => k.Frame).Distinct().ToList();
        if (frames.Count == 0)
        {
            (item.TranslateX, item.TranslateY) = Convert(0);
            return;
        }

        var points = frames.Select(f => (Frame: f, Value: Convert(f))).ToList();
        item.Keyframes[nameof(item.TranslateX)] = new KeyframeCurve(points.Select(p => new Keyframe(p.Frame, p.Value.X)));
        item.Keyframes[nameof(item.TranslateY)] = new KeyframeCurve(points.Select(p => new Keyframe(p.Frame, p.Value.Y)));
    }

    private static void AddEffect(TrackItem item, JsonObject node)
    {
        bool enabled = Bool(node["Enabled"], true);
        switch (Text(node["Type"]))
        {
            case "Chroma Key" when item.Effect<ChromaKeyEffect>() is null:
                item.Effects.Add(new ChromaKeyEffect
                {
                    KeyColor = ReadColor(node["KeyColor"], ChromaKeyEffect.DefaultKey),
                    Tolerance = Math.Clamp(Number(node["Tolerance"], 0.3) + 0.2, 0, 1),
                    IsEnabled = enabled
                });
                break;

            case "Color Correction" when item.Effect<ColorCorrectionEffect>() is null:
            {
                double contrast = Number(node["Contrast"], 1);
                var color = new ColorCorrectionEffect
                {
                    Contrast = contrast,
                    // Contrast used to pivot on black instead of mid grey.
                    Brightness = Number(node["Brightness"], 0) + 128 * (contrast - 1),
                    Gamma = Number(node["Gamma"], 1),
                    Saturation = Number(node["Saturation"], 1),
                    TintColor = ReadColor(node["TintColor"], Colors.White),
                    IsEnabled = enabled
                };
                // Selecting a clip used to add a neutral correction to it.
                if (!color.IsNeutral)
                    item.Effects.Add(color);
                break;
            }

            case "Blending" when Enum.TryParse<BlendMode>(Text(node["BlendMode"]), true, out var mode):
                item.BlendMode = mode;
                break;
        }
    }

    private static void ReadOutline(JsonObject root, Project project)
    {
        foreach (var entry in Items(root["StepOutlineEntries"]))
        {
            var segment = new RundownSegment { Title = Text(entry["Description"]) };
            if (TimeCode.TryParse(Text(entry["Timecode"]), project.Fps, out int frame))
                segment.StartFrame = frame;
            project.Rundown.Add(segment);
        }

        // Entries only had a starting point, so each one lasts until the next.
        var placed = project.Rundown.Where(s => s.StartFrame is not null).OrderBy(s => s.StartFrame).ToList();
        for (int i = 0; i < placed.Count; i++)
        {
            int end = i + 1 < placed.Count ? placed[i + 1].StartFrame!.Value : project.DurationFrames;
            if (end > placed[i].StartFrame)
                placed[i].EndFrame = end;
            else
                placed[i].StartFrame = null;
        }
    }

    // ── Tolerant readers: a wrong or missing value never stops a project from opening ──

    private static IEnumerable<JsonObject> Items(JsonNode? node)
    {
        var array = node as JsonArray ?? (node as JsonObject)?["$values"] as JsonArray;
        return array?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
    }

    private static string Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s ?? "" : "";

    private static bool Bool(JsonNode? node, bool fallback) => node is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

    private static double Number(JsonNode? node, double fallback) =>
        node is JsonValue v && v.TryGetValue(out double d) && double.IsFinite(d) ? d : fallback;

    private static int Size(JsonNode? node, int fallback) => Number(node, 0) is >= 1 and <= 16384 and var d ? (int)d : fallback;

    private static int Frames(JsonNode? node, double projectFps)
    {
        double frames = Number(node?["TotalFrames"], 0), fps = Number(node?["FPS"], projectFps);
        return fps <= 0 || Math.Abs(fps - projectFps) < 0.001
            ? (int)Math.Round(frames)
            : (int)Math.Round(frames * FrameRates.Exact(projectFps) / FrameRates.Exact(fps));
    }

    private static Color ReadColor(JsonNode? node, Color fallback) =>
        node is JsonObject c && Number(c["A"], 255) > 0
            ? Color.FromRgb((byte)Number(c["R"], fallback.R), (byte)Number(c["G"], fallback.G), (byte)Number(c["B"], fallback.B))
            : fallback;
}
