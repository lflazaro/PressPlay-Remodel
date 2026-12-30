using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PressPlay.Common;
using PressPlay.Models;

namespace PressPlay.Serialization;

public sealed class LoadedProject
{
    public required Project Project { get; init; }

    /// <summary>JPEG thumbnails by clip id, shown until (or instead of) reading the media.</summary>
    public Dictionary<string, byte[]> Thumbnails { get; init; } = new();

    /// <summary>Saved by a 0.x version. Saving converts it to the compressed format.</summary>
    public bool IsLegacy { get; init; }

    public List<string> Warnings { get; init; } = new();
}

/// <summary>Saves and opens .ppproj files.</summary>
public static class ProjectSerializer
{
    public const string Extension = ".ppproj";

    private const string ProjectTag = "PROJ";
    private const string ThumbnailTag = "THMB";

    public static byte[] Serialize(Project project, IReadOnlyDictionary<string, byte[]>? thumbnails = null)
    {
        project.FormatVersion = Project.CurrentFormatVersion;
        var sections = new List<ProjectSection> { new(ProjectTag, ProjectJson.ToBytes(project)) };
        if (thumbnails is { Count: > 0 })
            sections.Add(new ProjectSection(ThumbnailTag, PackThumbnails(thumbnails), Compress: false));
        return ProjectCodec.Encode(sections);
    }

    /// <summary>Reads any version: the compressed container, readable JSON, or a 0.x project.</summary>
    public static LoadedProject Deserialize(ReadOnlySpan<byte> data)
    {
        var warnings = new List<string>();

        if (ProjectCodec.IsContainer(data))
        {
            var sections = ProjectCodec.Decode(data);
            var json = sections.Find(s => s.Tag == ProjectTag)?.Data ?? throw new InvalidDataException("The file contains no project.");
            var project = ProjectJson.Parse(json, warnings);
            if (project.FormatVersion > Project.CurrentFormatVersion)
                warnings.Add("The project was saved by a newer version of PressPlay. Some details may be missing.");
            return new LoadedProject
            {
                Project = Sanitise(project),
                Thumbnails = UnpackThumbnails(sections.Find(s => s.Tag == ThumbnailTag)?.Data),
                Warnings = warnings
            };
        }

        if (data.StartsWith(Encoding.UTF8.Preamble))
            data = data[Encoding.UTF8.Preamble.Length..];

        JsonObject root;
        try
        {
            root = JsonNode.Parse(data) as JsonObject ?? throw new InvalidDataException("This is not a PressPlay project.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("This is not a PressPlay project.", ex);
        }

        return LegacyProjectReader.IsLegacy(root)
            ? new LoadedProject { Project = Sanitise(LegacyProjectReader.Read(root)), IsLegacy = true, Warnings = warnings }
            : new LoadedProject { Project = Sanitise(ProjectJson.Parse(data, warnings)), Warnings = warnings };
    }

    /// <summary>
    /// Writes to a temporary file first and swaps it in, so a power cut or a full disk can't destroy the
    /// previous version.
    /// </summary>
    public static void Save(Project project, string path, IReadOnlyDictionary<string, byte[]>? thumbnails = null)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        foreach (var clip in project.Clips)
            clip.RelativePath = clip.FilePath.Length > 0 ? Path.GetRelativePath(folder, clip.FilePath) : "";

        WriteAtomically(path, Serialize(project, thumbnails));
    }

    public static void WriteAtomically(string path, byte[] data)
    {
        var temporary = path + ".saving";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
        }
    }

    public static LoadedProject Load(string path)
    {
        var loaded = Deserialize(File.ReadAllBytes(path));
        ResolveMedia(loaded.Project, Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (loaded.IsLegacy || loaded.Project.Name is "" or "Untitled")
            loaded.Project.Name = Path.GetFileNameWithoutExtension(path);
        return loaded;
    }

    /// <summary>
    /// Finds media that moved together with the project. Whatever is still missing stays in the project,
    /// marked as offline, so it can be relinked.
    /// </summary>
    public static void ResolveMedia(Project project, string projectFolder)
    {
        foreach (var clip in project.Clips)
        {
            clip.Status = MediaStatus.Ready;
            if (File.Exists(clip.FilePath))
                continue;

            var candidates = new List<string>();
            if (clip.RelativePath.Length > 0)
                candidates.Add(Path.Combine(projectFolder, clip.RelativePath));
            if (clip.FileName.Length > 0)
            {
                candidates.Add(Path.Combine(projectFolder, clip.FileName));
                candidates.Add(Path.Combine(projectFolder, "Media", clip.FileName));
            }

            var found = candidates.Select(TryGetFullPath).FirstOrDefault(p => p is not null && File.Exists(p));
            if (found is not null)
                clip.FilePath = found;
            else
                clip.Status = MediaStatus.Offline;
        }

        // Logos and pictures inside the graphics aren't in the list of files, but they move with them.
        string Find(string path) => path.Length == 0 || File.Exists(path) ? path
            : new[] { Path.Combine(projectFolder, "Media", Path.GetFileName(path)), Path.Combine(projectFolder, Path.GetFileName(path)) }.FirstOrDefault(File.Exists) ?? path;
        project.Brand.LogoPath = Find(project.Brand.LogoPath);
        foreach (var graphic in project.AllItems.OfType<GraphicTrackItem>())
            graphic.MoveImages(Find);
    }

    private static string? TryGetFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>Repairs impossible values so nothing downstream has to defend itself against them.</summary>
    private static Project Sanitise(Project project)
    {
        if (!double.IsFinite(project.Fps) || project.Fps is < 1 or > 240) project.Fps = 25;
        project.Width = Math.Clamp(project.Width, 16, 8192) & ~1;
        project.Height = Math.Clamp(project.Height, 16, 8192) & ~1;
        if (!double.IsFinite(project.PixelsPerSecond) || project.PixelsPerSecond <= 0) project.PixelsPerSecond = 40;
        project.Playhead = Math.Max(0, project.Playhead);

        var ids = new HashSet<Guid>();
        foreach (var track in project.Tracks)
        {
            track.Height = double.IsFinite(track.Height) ? Math.Clamp(track.Height, Track.MinHeight, Track.MaxHeight) : Track.DefaultHeight;
            for (int i = track.Items.Count - 1; i >= 0; i--)
            {
                var item = track.Items[i];
                if (!track.Accepts(item))
                {
                    Log.Warn($"Dropped an item that doesn't belong on track {track.Name}.");
                    track.Items.RemoveAt(i);
                    continue;
                }
                if (!ids.Add(item.InstanceId))
                {
                    item.InstanceId = Guid.NewGuid();
                    ids.Add(item.InstanceId);
                }
                item.Position = Math.Max(0, item.Position);
                item.Length = Math.Max(1, item.Length);
                if (!double.IsFinite(item.Start)) item.Start = 0;
            }
        }
        return project;
    }

    private static byte[] PackThumbnails(IReadOnlyDictionary<string, byte[]> thumbnails)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(thumbnails.Count);
        foreach (var (id, jpeg) in thumbnails)
        {
            writer.Write(id);
            writer.Write(jpeg.Length);
            writer.Write(jpeg);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static Dictionary<string, byte[]> UnpackThumbnails(byte[]? data)
    {
        var result = new Dictionary<string, byte[]>();
        if (data is null)
            return result;
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var id = reader.ReadString();
                result[id] = reader.ReadBytes(reader.ReadInt32());
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or FormatException)
        {
            // Thumbnails are a convenience; the project itself is intact.
            Log.Warn($"Thumbnails could not be read: {ex.Message}");
        }
        return result;
    }
}
