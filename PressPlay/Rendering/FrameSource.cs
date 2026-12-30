using System.Collections.Concurrent;
using System.IO;
using OpenCvSharp;
using PressPlay.Common;
using PressPlay.Models;

namespace PressPlay.Rendering;

/// <summary>
/// Supplies decoded pictures at the size they are going to be drawn. Every clip on screen gets its own
/// decoder, so several uses of the same interview don't fight over one file position.
/// </summary>
public sealed class FrameSource : IDisposable
{
    private readonly record struct VideoKey(string Path, long Time, int Width, int Height);
    private readonly record struct StillKey(string Path, int Width, int Height);

    private sealed class Slot
    {
        public required string Path;
        public Guid Owner;
        public long LastUsed;
        public int Users;
        public VideoReader? Reader;
    }

    private readonly int _maxReaders;
    private readonly List<Slot> _slots = new();
    private readonly FrameCache<VideoKey> _videoCache;
    private readonly FrameCache<StillKey> _stillCache;
    private readonly ConcurrentDictionary<string, long> _failures = new();
    private bool _disposed;

    public FrameSource(long cacheBytes, int maxReaders = 10)
    {
        _maxReaders = maxReaders;
        _videoCache = new FrameCache<VideoKey>(cacheBytes);
        _stillCache = new FrameCache<StillKey>(Math.Max(192L * 1024 * 1024, cacheBytes / 3));
    }

    /// <summary>A sensible preview cache for this computer: an eighth of the memory, between 256 MB and 1.5 GB.</summary>
    public static long DefaultCacheBytes =>
        Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 8, 256L * 1024 * 1024, 1536L * 1024 * 1024);

    private static VideoKey KeyFor(string path, double seconds, int width, int height) => new(path, (long)Math.Round(seconds * 10_000), width, height);

    /// <summary>What the lighter editing copy looks like: upright, progressive, BT.709.</summary>
    private static MediaInfo ProxyInfo(MediaInfo original) => original with
    {
        Rotation = 0, PixelFormat = "yuv420p", ColorMatrix = "bt709", ColorTransfer = "", FieldOrder = "progressive"
    };

    /// <summary>The picture <paramref name="seconds"/> into the file, or null if it can't be read. The caller disposes it.</summary>
    public PixelBuffer? GetVideo(Guid owner, RenderMedia media, double seconds, int width, int height, bool useProxy)
    {
        var path = media.PathFor(useProxy);
        var info = ReferenceEquals(path, media.Path) ? media.Info : ProxyInfo(media.Info);
        seconds = Math.Max(0, seconds);
        var key = KeyFor(path, seconds, width, height);

        if (_videoCache.Get(key) is { } cached)
            return cached;
        if (_failures.TryGetValue(path, out long failedAt) && Environment.TickCount64 - failedAt < 3000)
            return null;

        var slot = Acquire(owner, path, seconds);
        try
        {
            lock (slot)
            {
                // Somebody may have decoded it while we were waiting.
                if (_videoCache.Get(key) is { } ready)
                    return ready;

                slot.Reader ??= new VideoReader(path, info);
                if (slot.Reader.Read(seconds) is not { } picture)
                    return null;

                var buffer = FrameConverter.Convert(picture, info, width, height);
                _videoCache.Add(key, buffer);
                return buffer;
            }
        }
        catch (Exception ex) when (ex is IOException or OpenCVException or OpenCvSharpException)
        {
            Log.Warn($"Cannot decode {Path.GetFileName(path)}: {ex.Message}");
            _failures[path] = Environment.TickCount64;
            return null;
        }
        finally
        {
            Release(slot);
        }
    }

    /// <summary>Decodes ahead of time, so a cut to another clip doesn't have to wait for its decoder.</summary>
    public void Prepare(Guid owner, RenderMedia media, double seconds, int width, int height, bool useProxy)
    {
        if (!_videoCache.Contains(KeyFor(media.PathFor(useProxy), Math.Max(0, seconds), width, height)))
            GetVideo(owner, media, seconds, width, height, useProxy)?.Dispose();
    }

    private Slot Acquire(Guid owner, string path, double seconds)
    {
        lock (_slots)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            long now = Environment.TickCount64;
            var slot = _slots.Find(s => s.Owner == owner && s.Path == path);

            // After a split the second half goes on where the first one ended: hand over the decoder.
            slot ??= _slots.Find(s => s.Users == 0 && s.Path == path && s.Reader is { } r && Math.Abs(r.Position - seconds) < 0.25);
            slot ??= _slots.Find(s => s.Users == 0 && s.Path == path && now - s.LastUsed > 1500);

            if (slot is null)
            {
                while (_slots.Count >= _maxReaders)
                {
                    var idle = _slots.Where(s => s.Users == 0).MinBy(s => s.LastUsed);
                    if (idle is null)
                        break;
                    _slots.Remove(idle);
                    idle.Reader?.Dispose();
                }
                slot = new Slot { Path = path };
                _slots.Add(slot);
            }

            slot.Owner = owner;
            slot.LastUsed = now;
            slot.Users++;
            return slot;
        }
    }

    private void Release(Slot slot)
    {
        lock (_slots)
        {
            slot.Users--;
            slot.LastUsed = Environment.TickCount64;
            if (_disposed && slot.Users == 0)
                slot.Reader?.Dispose();
        }
    }

    /// <summary>A still picture. The caller disposes it.</summary>
    public PixelBuffer GetStill(string path, int width, int height)
    {
        var key = new StillKey(path, width, height);
        if (_stillCache.Get(key) is { } cached)
            return cached;

        lock (_stillCache)
        {
            if (_stillCache.Get(key) is { } ready)
                return ready;

            var originalKey = new StillKey(path, 0, 0);
            var original = _stillCache.Get(originalKey);
            if (original is null)
            {
                original = StillImages.LoadOrPlaceholder(path);
                _stillCache.Add(originalKey, original);
            }

            if (original.Width == width && original.Height == height)
                return original;

            using (original)
            {
                var resized = FrameConverter.Resize(original, width, height);
                _stillCache.Add(key, resized);
                return resized;
            }
        }
    }

    /// <summary>Forgets a file, e.g. because it was relinked or replaced.</summary>
    public void Forget(string path)
    {
        _videoCache.RemoveWhere(k => string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase));
        _stillCache.RemoveWhere(k => string.Equals(k.Path, path, StringComparison.OrdinalIgnoreCase));
        _failures.TryRemove(path, out _);
        CloseReaders(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Closes every idle decoder and empties the caches.</summary>
    public void Clear()
    {
        _videoCache.Clear();
        _stillCache.Clear();
        _failures.Clear();
        CloseReaders(_ => true);
    }

    private void CloseReaders(Predicate<Slot> condition)
    {
        lock (_slots)
            for (int i = _slots.Count - 1; i >= 0; i--)
                if (_slots[i].Users == 0 && condition(_slots[i]))
                {
                    _slots[i].Reader?.Dispose();
                    _slots.RemoveAt(i);
                }
    }

    public void Dispose()
    {
        lock (_slots)
            _disposed = true;
        Clear();
    }
}
