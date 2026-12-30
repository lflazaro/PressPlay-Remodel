using System.Collections.Concurrent;

namespace PressPlay.Rendering;

/// <summary>
/// A picture as video encoders want it: a plane of brightness and one of colour at half size (NV12, BT.709).
/// The arrays are recycled once every owner has disposed theirs. Nobody writes to a picture after it is made.
/// </summary>
public sealed class PlanarFrame : IDisposable
{
    private static readonly ConcurrentDictionary<int, ConcurrentBag<byte[]>> Pool = new();
    private byte[]? _data;
    private int _owners = 1;

    public int Width { get; }
    public int Height { get; }
    public byte[] Data => _data ?? throw new ObjectDisposedException(nameof(PlanarFrame));

    public static int SizeOf(int width, int height) => width * height * 3 / 2;

    public PlanarFrame(int width, int height) : this(width, height, SizeOf(width, height)) { }

    /// <summary>Another owner of the same picture.</summary>
    public PlanarFrame Share()
    {
        Interlocked.Increment(ref _owners);
        return this;
    }

    private PlanarFrame(int width, int height, int size)
    {
        (Width, Height) = (width, height);
        _data = Pool.TryGetValue(size, out var bag) && bag.TryTake(out var recycled) ? recycled : GC.AllocateUninitializedArray<byte>(size, pinned: true);
    }

    public static unsafe PlanarFrame FromPixels(PixelBuffer picture)
    {
        var frame = new PlanarFrame(picture.Width, picture.Height);
        fixed (byte* target = frame.Data)
            PixelOps.ToNv12(picture, target, bt709: true);
        return frame;
    }

    /// <summary>The pixels themselves, without padding, for encoders that keep the full colour.</summary>
    public static unsafe PlanarFrame PackRgb(PixelBuffer picture)
    {
        int row = picture.Width * 4;
        var frame = new PlanarFrame(picture.Width, picture.Height, row * picture.Height);
        fixed (byte* target = frame.Data)
            for (int y = 0; y < picture.Height; y++)
                Buffer.MemoryCopy(picture.Row(y), target + (long)y * row, row, row);
        return frame;
    }

    public PixelBuffer ToPixels()
    {
        var picture = PixelBuffer.Rent(Width, Height);
        PixelOps.FromNv12(Data, picture);
        picture.IsOpaque = true;
        return picture;
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref _owners) == 0 && Interlocked.Exchange(ref _data, null) is { } data)
            Pool.GetOrAdd(data.Length, _ => new ConcurrentBag<byte[]>()).Add(data);
    }

    public static void TrimPool() => Pool.Clear();
}
