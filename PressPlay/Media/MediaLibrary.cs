using System.IO;
using System.Windows.Media.Imaging;
using PressPlay.Audio;
using PressPlay.Common;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Media;

/// <summary>
/// The files of the open project: finds out what they are, prepares what editing needs (posters, sound,
/// lighter copies) without anybody waiting for it, and notices when they disappear or change on disk.
/// Used from the UI thread; the work happens elsewhere.
/// </summary>
public sealed class MediaLibrary(AppSettings settings, PcmStore sound, ThumbnailService thumbnails, ProxyService proxies, FrameSource frames)
{
    private readonly SemaphoreSlim _probes = new(3);
    private readonly Dictionary<string, byte[]> _posters = new();
    private Project _project = new();

    /// <summary>Small pictures that travel inside the project file, so it looks right even without its media.</summary>
    public IReadOnlyDictionary<string, byte[]> Posters => _posters;

    /// <summary>A file was analysed, found, lost or changed. The timeline has to be built again.</summary>
    public event Action<ProjectClip>? Changed;

    /// <summary>A clip has a picture to be shown with.</summary>
    public event Action<ProjectClip>? PosterChanged;

    public void Attach(Project project, IReadOnlyDictionary<string, byte[]>? posters = null)
    {
        _project = project;
        _posters.Clear();
        foreach (var (id, data) in posters ?? new Dictionary<string, byte[]>())
            _posters[id] = data;

        foreach (var clip in project.Clips)
        {
            if (_posters.TryGetValue(clip.Id, out var data))
                clip.Thumbnail = ThumbnailService.FromJpeg(data);
            if (File.Exists(clip.FilePath))
                _ = PrepareAsync(clip, probe: clip.Info.FileSize == 0 || IsDifferent(clip));
            else
                MarkMissing(clip);
        }
    }

    // ── Bringing files in ───────────────────────────────────────────────────

    /// <summary>
    /// Adds files, or everything inside folders. Files that were already there are returned too, but not
    /// added twice. The clips are listed at once and analysed in the background.
    /// </summary>
    public List<ProjectClip> Add(IEnumerable<string> paths)
    {
        var result = new List<ProjectClip>();
        foreach (var path in Expand(paths))
        {
            if (_project.Clips.FirstOrDefault(c => string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                result.Add(known);
                continue;
            }
            var clip = new ProjectClip(path);
            _project.Clips.Add(clip);
            result.Add(clip);
            _ = PrepareAsync(clip, probe: true);
        }
        return result;
    }

    private static IEnumerable<string> Expand(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 };
                foreach (var file in Directory.EnumerateFiles(path, "*", options).Where(FileFormats.IsMedia).Order(StringComparer.CurrentCultureIgnoreCase).Take(2000))
                    yield return Path.GetFullPath(file);
            }
            else if (File.Exists(path) && FileFormats.IsMedia(path))
                yield return Path.GetFullPath(path);
        }
    }

    /// <summary>Waits until a clip has been analysed. False if it can't be used.</summary>
    public async Task<bool> WhenReadyAsync(ProjectClip clip)
    {
        while (clip.IsAnalysing)
            await Task.Delay(30);
        return clip.Status == MediaStatus.Ready;
    }

    private async Task PrepareAsync(ProjectClip clip, bool probe)
    {
        var project = _project;
        if (probe)
        {
            clip.Status = MediaStatus.Analysing;
            clip.StatusText = "Analysing…";
            await _probes.WaitAsync();
            try
            {
                clip.Info = await Task.Run(() => MediaProbe.ProbeAsync(clip.FilePath));
                clip.Status = MediaStatus.Ready;
                clip.StatusText = "";
            }
            catch (Exception ex)
            {
                Log.Warn($"{clip.FilePath}: {ex.Message}");
                clip.Status = File.Exists(clip.FilePath) ? MediaStatus.Failed : MediaStatus.Offline;
                clip.StatusText = clip.Status == MediaStatus.Failed ? $"Can't be used: {ex.Message}" : "File not found";
            }
            finally
            {
                _probes.Release();
            }
        }
        else
        {
            clip.Status = MediaStatus.Ready;
            clip.StatusText = "";
        }

        if (project != _project)
            return;
        Changed?.Invoke(clip);
        if (clip.Status != MediaStatus.Ready)
            return;

        if (clip.Info.IsHeavy && ProxyService.Existing(clip.FilePath) is { } ready)
        {
            clip.ProxyPath = ready;
            Changed?.Invoke(clip);
        }
        if (clip.Thumbnail is null || probe)
            await MakePosterAsync(clip);
        if (project != _project)
            return;

        // Sound first: it is quick and playing is not possible without it.
        if (clip.Info.HasAudio)
            _ = sound.GetAsync(Describe(clip), new AudioVariant(1, false, false), 0, clip.Info.Duration);
        if (clip.Info.IsHeavy && clip.ProxyPath is null && settings.UseProxies)
            await MakeProxyAsync(clip);
    }

    public static RenderMedia Describe(ProjectClip clip) => new(clip.Id, clip.FilePath, clip.ProxyPath, clip.Info, clip.AudioDelay, !clip.IsOffline);

    private async Task MakePosterAsync(ProjectClip clip)
    {
        var project = _project;
        try
        {
            if (await thumbnails.PosterAsync(clip.FilePath, clip.Info) is not { } poster || project != _project)
                return;
            clip.Thumbnail = poster;
            PosterChanged?.Invoke(clip);
            var data = await Task.Run(() => ThumbnailService.ToJpeg(poster));
            // Another project may have been opened in the meantime.
            if (project == _project) _posters[clip.Id] = data;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Poster of {clip.FileName}: {ex.Message}");
        }
    }

    public async Task MakeProxyAsync(ProjectClip clip)
    {
        var project = _project;
        try
        {
            var path = await proxies.GetAsync(clip.FilePath, clip.Info);
            if (path is null || project != _project)
                return;
            clip.ProxyPath = path;
            Changed?.Invoke(clip);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Lighter copy of {clip.FileName}: {ex.Message}");
        }
    }

    // ── Files that move or change ───────────────────────────────────────────

    private void MarkMissing(ProjectClip clip)
    {
        clip.Status = MediaStatus.Offline;
        clip.StatusText = "File not found";
    }

    private static bool IsDifferent(ProjectClip clip)
    {
        var file = new FileInfo(clip.FilePath);
        // Memory cards and network drives round the time.
        return file.Exists && (file.Length != clip.Info.FileSize || Math.Abs((file.LastWriteTimeUtc - clip.Info.FileTimeUtc).TotalSeconds) > 3);
    }

    private bool _isChecking;

    /// <summary>Looks at the disk again. Called when the user comes back to the program.</summary>
    public async Task CheckAsync()
    {
        if (_isChecking)
            return;
        _isChecking = true;
        try
        {
            var clips = _project.Clips.Where(c => !c.IsAnalysing).ToList();
            var project = _project;
            var states = await Task.Run(() => clips.Select(c => (Exists: File.Exists(c.FilePath), IsDifferent: c.Info.FileSize > 0 && IsDifferent(c))).ToList());
            if (project != _project)
                return;
            for (int i = 0; i < clips.Count; i++)
            {
                var (clip, state) = (clips[i], states[i]);
                if (!state.Exists && !clip.IsOffline)
                {
                    frames.Forget(clip.FilePath);
                    MarkMissing(clip);
                    Changed?.Invoke(clip);
                }
                else if (state.Exists && (clip.IsOffline || state.IsDifferent))
                {
                    Forget(clip.FilePath);
                    _ = PrepareAsync(clip, probe: true);
                }
            }
        }
        finally
        {
            _isChecking = false;
        }
    }

    private void Forget(string path)
    {
        frames.Forget(path);
        sound.Forget(path);
        thumbnails.Forget(path);
    }

    /// <summary>
    /// Points a clip to another file. Other missing clips are looked for by name in the same folder, so one
    /// answer is usually enough for the whole project. Returns how many were found.
    /// </summary>
    public int Relink(ProjectClip clip, string newPath)
    {
        var oldFolder = Path.GetDirectoryName(clip.FilePath) ?? "";
        Point(clip, newPath);
        int found = 1;
        var folder = Path.GetDirectoryName(newPath)!;
        foreach (var other in _project.Clips.Where(c => c.IsOffline && c != clip).ToList())
        {
            // The same place relative to the first one, or simply the same folder.
            var relative = Path.GetRelativePath(oldFolder.Length > 0 ? oldFolder : folder, other.FilePath);
            foreach (var candidate in new[] { Path.Combine(folder, relative), Path.Combine(folder, other.FileName) })
                if (!Path.IsPathRooted(relative) && File.Exists(candidate))
                {
                    Point(other, Path.GetFullPath(candidate));
                    found++;
                    break;
                }
        }
        return found;
    }

    private void Point(ProjectClip clip, string path)
    {
        Forget(clip.FilePath);
        clip.FilePath = path;
        clip.ProxyPath = null;
        _ = PrepareAsync(clip, probe: true);
    }

    /// <summary>Uses a frame of the clip as its picture in the bin.</summary>
    public async Task SetPosterAsync(ProjectClip clip, BitmapSource picture)
    {
        clip.Thumbnail = picture;
        PosterChanged?.Invoke(clip);
        _posters[clip.Id] = await Task.Run(() => ThumbnailService.ToJpeg(picture));
    }

    public void CountUses()
    {
        var uses = _project.AllItems.OfType<MediaTrackItem>().GroupBy(i => i.ClipId).ToDictionary(g => g.Key, g => g.Count());
        foreach (var clip in _project.Clips)
            clip.UseCount = uses.GetValueOrDefault(clip.Id);
    }

    /// <summary>Removes a clip and every use of it.</summary>
    public void Remove(ProjectClip clip)
    {
        foreach (var track in _project.Tracks)
            foreach (var item in track.Items.OfType<MediaTrackItem>().Where(i => i.ClipId == clip.Id).ToList())
                track.Items.Remove(item);
        _project.Clips.Remove(clip);
    }
}
