using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using OpenCvSharp;
using SkiaSharp;

namespace PressPlay.Rendering;

/// <summary>
/// A picture in native memory: 8-bit BGRA with premultiplied alpha. Buffers are reference counted and
/// recycled, because allocating several 8 MB frames per tick is what makes the garbage collector stutter.
/// </summary>
public sealed unsafe class PixelBuffer : IDisposable
{
    private const int Alignment = 64;
    private const long MaxPooledBytes = 384L * 1024 * 1024;

    private static readonly ConcurrentDictionary<nuint, ConcurrentBag<IntPtr>> Pool = new();
    private static long _pooledBytes;

    private IntPtr _data;
    private int _references = 1;

    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }

    /// <summary>Every pixel is known to be opaque, so it can be copied instead of blended.</summary>
    public bool IsOpaque { get; set; }

    public byte* Data => (byte*)_data;
    public IntPtr Pointer => _data;
    public long ByteCount => (long)Stride * Height;

    private PixelBuffer(int width, int height)
    {
        Width = width;
        Height = height;
        Stride = (width * 4 + Alignment - 1) / Alignment * Alignment;

        var size = (nuint)ByteCount;
        if (Pool.TryGetValue(size, out var bag) && bag.TryTake(out var recycled))
        {
            Interlocked.Add(ref _pooledBytes, -(long)size);
            _data = recycled;
        }
        else
        {
            _data = (IntPtr)NativeMemory.AlignedAlloc(size, Alignment);
        }
    }

    /// <summary>The contents are whatever was there before.</summary>
    public static PixelBuffer Rent(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        return new PixelBuffer(width, height);
    }

    public byte* Row(int y) => Data + (long)y * Stride;

    /// <summary>Another owner. Each owner must dispose its own reference.</summary>
    public PixelBuffer AddReference()
    {
        while (true)
        {
            int current = Volatile.Read(ref _references);
            ObjectDisposedException.ThrowIf(current <= 0, this);
            if (Interlocked.CompareExchange(ref _references, current + 1, current) == current)
                return this;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _references) != 0)
            return;
        GC.SuppressFinalize(this);
        Free();
    }

    ~PixelBuffer() => Free();

    private void Free()
    {
        var data = Interlocked.Exchange(ref _data, IntPtr.Zero);
        if (data == IntPtr.Zero)
            return;

        long size = ByteCount;
        if (Interlocked.Add(ref _pooledBytes, size) <= MaxPooledBytes)
        {
            Pool.GetOrAdd((nuint)size, _ => new ConcurrentBag<IntPtr>()).Add(data);
            return;
        }

        Interlocked.Add(ref _pooledBytes, -size);
        NativeMemory.AlignedFree((void*)data);
    }

    /// <summary>Releases the recycled buffers, e.g. after an export or when a project is closed.</summary>
    public static void TrimPool()
    {
        foreach (var (size, bag) in Pool)
            while (bag.TryTake(out var data))
            {
                Interlocked.Add(ref _pooledBytes, -(long)size);
                NativeMemory.AlignedFree((void*)data);
            }
    }

    public void Clear(byte alpha = 0)
    {
        var span = new Span<uint>(Data, (int)(ByteCount / 4));
        span.Fill((uint)alpha << 24);
        IsOpaque = alpha == 255;
    }

    public void CopyTo(PixelBuffer target)
    {
        if (target.Width != Width || target.Height != Height)
            throw new ArgumentException("The buffers have different sizes.");
        Buffer.MemoryCopy(Data, target.Data, target.ByteCount, ByteCount);
        target.IsOpaque = IsOpaque;
    }

    /// <summary>OpenCV view of the same memory.</summary>
    public Mat AsMat() => Mat.FromPixelData(Height, Width, MatType.CV_8UC4, _data, Stride);

    public SKImageInfo ImageInfo => new(Width, Height, SKColorType.Bgra8888, IsOpaque ? SKAlphaType.Opaque : SKAlphaType.Premul);

    /// <summary>Skia view of the same memory. The buffer must outlive it.</summary>
    public SKImage AsImage() => SKImage.FromPixels(ImageInfo, _data, Stride);
}
