using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using PressPlay.Effects;

namespace PressPlay.Rendering;

/// <summary>
/// The per-pixel loops. They hold no state, split the picture into horizontal bands over the available
/// cores and use AVX2 when the processor has it; the scalar versions give the same result on any other.
/// </summary>
public static unsafe class PixelOps
{
    /// <summary>Set to 1 while exporting, where whole frames already run in parallel.</summary>
    [ThreadStatic] private static int _threads;

    public static IDisposable LimitThreads(int threads)
    {
        int previous = _threads;
        _threads = threads;
        return new Restore(previous);
    }

    private sealed class Restore(int previous) : IDisposable
    {
        public void Dispose() => _threads = previous;
    }

    internal static int Threads => _threads > 0 ? _threads : Environment.ProcessorCount;

    /// <summary>Runs <paramref name="body"/>(firstRow, endRow) over bands of an even number of rows.</summary>
    public static void ForBands(int height, int width, Action<int, int> body)
    {
        // Below about a quarter of a megapixel, starting threads costs more than it saves.
        int bands = (long)width * height < 200_000 ? 1 : Math.Min(Threads, Math.Max(1, height / 16));
        if (bands == 1)
        {
            body(0, height);
            return;
        }

        int step = (height / bands + 1) & ~1;
        Parallel.For(0, bands, new ParallelOptions { MaxDegreeOfParallelism = bands }, i =>
        {
            int from = Math.Min(height, i * step), to = i == bands - 1 ? height : Math.Min(height, from + step);
            if (from < to)
                body(from, to);
        });
    }

    // ── Colour matrix and gamma ─────────────────────────────────────────────

    private const int MatrixShift = 12;

    /// <summary>Applies a colour matrix in place. Correct for premultiplied pixels too.</summary>
    public static void ApplyMatrix(PixelBuffer buffer, in ColorMatrix matrix)
    {
        if (matrix.IsIdentity)
            return;

        // Coefficients in 4.12 fixed point and memory order (B, G, R, A). Multiplying the constant by the
        // pixel's alpha is what makes it right for premultiplied colours.
        static short Q(double v) => (short)Math.Clamp(Math.Round(v * (1 << MatrixShift)), short.MinValue, short.MaxValue);
        var toB = Vector64.Create(Q(matrix.BB), Q(matrix.BG), Q(matrix.BR), Q(matrix.B0 / 255));
        var toG = Vector64.Create(Q(matrix.GB), Q(matrix.GG), Q(matrix.GR), Q(matrix.G0 / 255));
        var toR = Vector64.Create(Q(matrix.RB), Q(matrix.RG), Q(matrix.RR), Q(matrix.R0 / 255));

        int width = buffer.Width;
        ForBands(buffer.Height, width, (from, to) =>
        {
            for (int y = from; y < to; y++)
                MatrixRow(buffer.Row(y), width, toB, toG, toR);
        });
    }

    private static void MatrixRow(byte* p, int width, Vector64<short> toB, Vector64<short> toG, Vector64<short> toR)
    {
        int x = 0;
        if (Avx2.IsSupported)
        {
            var b = Vector256.Create(toB.AsInt64().ToScalar()).AsInt16();
            var g = Vector256.Create(toG.AsInt64().ToScalar()).AsInt16();
            var r = Vector256.Create(toR.AsInt64().ToScalar()).AsInt16();
            var a = Vector256.Create(Vector64.Create((short)0, 0, 0, 1 << MatrixShift).AsInt64().ToScalar()).AsInt16();
            var half = Vector256.Create(1 << (MatrixShift - 1));
            var spreadAlpha = Vector256.Create((byte)3, 3, 3, 3, 7, 7, 7, 7, 11, 11, 11, 11, 15, 15, 15, 15, 3, 3, 3, 3, 7, 7, 7, 7, 11, 11, 11, 11, 15, 15, 15, 15);

            for (; x <= width - 8; x += 8)
            {
                var pixels = Avx.LoadVector256(p + x * 4);
                var lo = Avx2.UnpackLow(pixels, Vector256<byte>.Zero).AsInt16();
                var hi = Avx2.UnpackHigh(pixels, Vector256<byte>.Zero).AsInt16();
                var packed = Avx2.PackUnsignedSaturate(
                    Avx2.PackSignedSaturate(Pixels(lo, b, g, r, a, half, 0), Pixels(lo, b, g, r, a, half, 1)),
                    Avx2.PackSignedSaturate(Pixels(hi, b, g, r, a, half, 0), Pixels(hi, b, g, r, a, half, 1)));
                Avx.Store(p + x * 4, Avx2.Min(packed, Avx2.Shuffle(packed, spreadAlpha)));
            }
        }

        for (; x < width; x++)
        {
            byte* q = p + x * 4;
            int b = q[0], g = q[1], r = q[2], alpha = q[3];
            q[0] = Fixed(b, g, r, alpha, toB);
            q[1] = Fixed(b, g, r, alpha, toG);
            q[2] = Fixed(b, g, r, alpha, toR);
        }
    }

    /// <summary>Two transformed pixels per lane, as 32-bit B, G, R, A.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Pixels(Vector256<short> source, Vector256<short> b, Vector256<short> g, Vector256<short> r, Vector256<short> a, Vector256<int> half, int which)
    {
        // [B0 B1 G0 G1] and [R0 R1 A0 A1] per lane…
        var bg = Avx2.HorizontalAdd(Avx2.MultiplyAddAdjacent(source, b), Avx2.MultiplyAddAdjacent(source, g));
        var ra = Avx2.HorizontalAdd(Avx2.MultiplyAddAdjacent(source, r), Avx2.MultiplyAddAdjacent(source, a));
        // …to [B0 G0 R0 A0] or [B1 G1 R1 A1].
        bg = Avx2.Shuffle(bg, 0b11_01_10_00);
        ra = Avx2.Shuffle(ra, 0b11_01_10_00);
        var pixel = which == 0
            ? Avx2.UnpackLow(bg.AsInt64(), ra.AsInt64()).AsInt32()
            : Avx2.UnpackHigh(bg.AsInt64(), ra.AsInt64()).AsInt32();
        return Avx2.ShiftRightArithmetic(Avx2.Add(pixel, half), MatrixShift);
    }

    private static byte Fixed(int b, int g, int r, int a, Vector64<short> k)
    {
        int v = (b * k.GetElement(0) + g * k.GetElement(1) + r * k.GetElement(2) + a * k.GetElement(3) + (1 << (MatrixShift - 1))) >> MatrixShift;
        return (byte)Math.Clamp(v, 0, a);
    }

    public static void ApplyGamma(PixelBuffer buffer, double gamma)
    {
        if (Math.Abs(gamma - 1) < 0.001)
            return;

        var table = new byte[256];
        for (int i = 0; i < 256; i++)
            table[i] = (byte)Math.Round(Math.Pow(i / 255.0, gamma) * 255);

        int width = buffer.Width;
        ForBands(buffer.Height, width, (from, to) =>
        {
            fixed (byte* lut = table)
                for (int y = from; y < to; y++)
                {
                    byte* p = buffer.Row(y);
                    for (byte* end = p + width * 4; p < end; p += 4)
                    {
                        int a = p[3];
                        if (a == 255)
                        {
                            p[0] = lut[p[0]];
                            p[1] = lut[p[1]];
                            p[2] = lut[p[2]];
                        }
                        else if (a != 0)
                        {
                            for (int c = 0; c < 3; c++)
                                p[c] = (byte)((lut[Math.Min(255, (p[c] * 255 + a / 2) / a)] * a + 127) / 255);
                        }
                    }
                }
        });
    }

    // ── Chroma key ──────────────────────────────────────────────────────────

    /// <summary>
    /// Colour-difference keying. Each colour is split into the part that points towards the key and the
    /// part across it; what sticks out of a wedge around the key is background. The same amount is
    /// subtracted from the colour, which cleans the spill without a separate pass.
    /// </summary>
    public static void ChromaKey(PixelBuffer buffer, ChromaKeyEffect effect)
    {
        var key = effect.KeyColor;
        float kr = key.R / 255f, kg = key.G / 255f, kb = key.B / 255f;
        float keyCb = -0.1146f * kr - 0.3854f * kg + 0.5f * kb;
        float keyCr = 0.5f * kr - 0.4542f * kg - 0.0458f * kb;
        float length = MathF.Sqrt(keyCb * keyCb + keyCr * keyCr);
        if (length < 0.02f)
            return; // A grey key would make the whole picture transparent.

        // Tolerance opens the wedge from 12° to 78° each side.
        double halfAngle = (12 + Math.Clamp(effect.Tolerance, 0, 1) * 66) * Math.PI / 180;
        // Below this share of the key's own colourfulness it is only spill on the subject, not background.
        float low = (float)(0.06 + 0.2 * Math.Clamp(1 - effect.Tolerance, 0, 1));
        float shrink = (float)Math.Clamp(effect.EdgeShrink, 0, 1);
        float width = 0.04f + 0.7f * (float)Math.Clamp(effect.Softness, 0, 1);
        low *= 1 - 0.8f * shrink;
        width *= 1 - 0.6f * shrink;

        var k = new KeyConstants
        {
            Kx = keyCb / length,
            Ky = keyCr / length,
            Slope = (float)(1 / Math.Tan(halfAngle)),
            InverseLength = 1 / length,
            Low = low,
            InverseWidth = 1 / width,
            Spill = (float)Math.Clamp(effect.SpillSuppression, 0, 1)
        };
        k.SpillR = -1.5748f * k.Ky * k.Spill;
        k.SpillG = (0.1873f * k.Kx + 0.4681f * k.Ky) * k.Spill;
        k.SpillB = -1.8556f * k.Kx * k.Spill;

        bool matte = effect.ShowMatte;
        int pixels = buffer.Width;
        ForBands(buffer.Height, pixels, (from, to) =>
        {
            for (int y = from; y < to; y++)
                KeyRow(buffer.Row(y), pixels, k, matte);
        });
        buffer.IsOpaque = matte;
    }

    private struct KeyConstants
    {
        public float Kx, Ky, Slope, InverseLength, Low, InverseWidth, Spill, SpillR, SpillG, SpillB;
    }

    private static void KeyRow(byte* p, int width, in KeyConstants k, bool matte)
    {
        int x = 0;
        if (Avx2.IsSupported)
        {
            var scale = Vector256.Create(1 / 255f);
            var mask = Vector256.Create(0xFF);
            var zero = Vector256<float>.Zero;
            var one = Vector256.Create(1f);

            for (; x <= width - 8; x += 8)
            {
                var pixels = Avx.LoadVector256((int*)(p + x * 4));
                var b = Avx.Multiply(Avx.ConvertToVector256Single(Avx2.And(pixels, mask)), scale);
                var g = Avx.Multiply(Avx.ConvertToVector256Single(Avx2.And(Avx2.ShiftRightLogical(pixels, 8), mask)), scale);
                var r = Avx.Multiply(Avx.ConvertToVector256Single(Avx2.And(Avx2.ShiftRightLogical(pixels, 16), mask)), scale);
                var a = Avx.Multiply(Avx.ConvertToVector256Single(Avx2.ShiftRightLogical(pixels, 24)), scale);

                var cb = r * Vector256.Create(-0.1146f) + g * Vector256.Create(-0.3854f) + b * Vector256.Create(0.5f);
                var cr = r * Vector256.Create(0.5f) + g * Vector256.Create(-0.4542f) + b * Vector256.Create(-0.0458f);
                var along = cb * Vector256.Create(k.Kx) + cr * Vector256.Create(k.Ky);
                var across = Vector256.Abs(cr * Vector256.Create(k.Kx) - cb * Vector256.Create(k.Ky));
                var amount = Avx.Max(zero, along - across * Vector256.Create(k.Slope));

                var t = Avx.Min(one, Avx.Max(zero, (amount * Vector256.Create(k.InverseLength) - Vector256.Create(k.Low)) * Vector256.Create(k.InverseWidth)));
                var alpha = one - t * t * (Vector256.Create(3f) - t - t);

                if (matte)
                {
                    r = g = b = alpha;
                    a = one;
                }
                else
                {
                    r = Avx.Min(one, Avx.Max(zero, r + amount * Vector256.Create(k.SpillR))) * alpha;
                    g = Avx.Min(one, Avx.Max(zero, g + amount * Vector256.Create(k.SpillG))) * alpha;
                    b = Avx.Min(one, Avx.Max(zero, b + amount * Vector256.Create(k.SpillB))) * alpha;
                    a *= alpha;
                }

                var to255 = Vector256.Create(255f);
                var result = Avx2.Or(
                    Avx2.Or(Avx.ConvertToVector256Int32(b * to255), Avx2.ShiftLeftLogical(Avx.ConvertToVector256Int32(g * to255), 8)),
                    Avx2.Or(Avx2.ShiftLeftLogical(Avx.ConvertToVector256Int32(r * to255), 16), Avx2.ShiftLeftLogical(Avx.ConvertToVector256Int32(a * to255), 24)));
                Avx.Store((int*)(p + x * 4), result);
            }
        }

        for (; x < width; x++)
        {
            byte* q = p + x * 4;
            float b = q[0] / 255f, g = q[1] / 255f, r = q[2] / 255f, a = q[3] / 255f;
            float cb = -0.1146f * r - 0.3854f * g + 0.5f * b, cr = 0.5f * r - 0.4542f * g - 0.0458f * b;
            float along = cb * k.Kx + cr * k.Ky, across = MathF.Abs(cr * k.Kx - cb * k.Ky);
            float amount = MathF.Max(0, along - across * k.Slope);
            float t = Math.Clamp((amount * k.InverseLength - k.Low) * k.InverseWidth, 0, 1);
            float alpha = 1 - t * t * (3 - 2 * t);
            if (matte)
            {
                q[0] = q[1] = q[2] = Byte(alpha);
                q[3] = 255;
                continue;
            }
            q[0] = Byte(Math.Clamp(b + amount * k.SpillB, 0, 1) * alpha);
            q[1] = Byte(Math.Clamp(g + amount * k.SpillG, 0, 1) * alpha);
            q[2] = Byte(Math.Clamp(r + amount * k.SpillR, 0, 1) * alpha);
            q[3] = Byte(a * alpha);
        }
    }

    private static byte Byte(float v) => (byte)MathF.Round(v * 255);

    // ── Blending through a mask ─────────────────────────────────────────────

    /// <summary>target = target + (source − target) · mask, for a rectangle of opaque or premultiplied pixels.</summary>
    public static void BlendMasked(byte* target, long targetStride, byte* source, long sourceStride, byte* mask, long maskStride, int width, int height)
    {
        ForBands(height, width, (from, to) =>
        {
            for (int y = from; y < to; y++)
            {
                byte* t = target + y * targetStride, s = source + y * sourceStride, m = mask + y * maskStride;
                for (int x = 0; x < width; x++, t += 4, s += 4)
                {
                    int w = m[x];
                    if (w == 0)
                        continue;
                    if (w == 255)
                    {
                        *(uint*)t = *(uint*)s;
                        continue;
                    }
                    for (int c = 0; c < 4; c++)
                        t[c] = (byte)((t[c] * (255 - w) + s[c] * w + 127) / 255);
                }
            }
        });
    }

    // ── Transitions ─────────────────────────────────────────────────────────

    /// <summary>target = target · (1 − amount) + source · amount</summary>
    public static void Mix(PixelBuffer target, PixelBuffer source, double amount)
    {
        int weight = (int)Math.Round(Math.Clamp(amount, 0, 1) * 256), width = target.Width;
        if (weight == 0)
            return;
        ForBands(target.Height, width, (from, to) =>
        {
            for (int y = from; y < to; y++)
                MixRow(target.Row(y), source.Row(y), width * 4, weight);
        });
    }

    private static void MixRow(byte* t, byte* s, int count, int weight)
    {
        int i = 0;
        if (Avx2.IsSupported)
        {
            var sw = Vector256.Create((ushort)weight);
            var tw = Vector256.Create((ushort)(256 - weight));
            var half = Vector256.Create((ushort)128);
            for (; i <= count - 32; i += 32)
            {
                var a = Avx.LoadVector256(t + i);
                var b = Avx.LoadVector256(s + i);
                var lo = Avx2.Add(Avx2.MultiplyLow(Avx2.UnpackLow(a, Vector256<byte>.Zero).AsUInt16(), tw), Avx2.MultiplyLow(Avx2.UnpackLow(b, Vector256<byte>.Zero).AsUInt16(), sw));
                var hi = Avx2.Add(Avx2.MultiplyLow(Avx2.UnpackHigh(a, Vector256<byte>.Zero).AsUInt16(), tw), Avx2.MultiplyLow(Avx2.UnpackHigh(b, Vector256<byte>.Zero).AsUInt16(), sw));
                Avx.Store(t + i, Avx2.PackUnsignedSaturate(
                    Avx2.ShiftRightLogical(Avx2.Add(lo, half), 8).AsInt16(),
                    Avx2.ShiftRightLogical(Avx2.Add(hi, half), 8).AsInt16()));
            }
        }
        for (; i < count; i++)
            t[i] = (byte)((t[i] * (256 - weight) + s[i] * weight + 128) >> 8);
    }

    /// <summary>Uncovers <paramref name="source"/> from left to right behind a slightly soft edge.</summary>
    public static void Wipe(PixelBuffer target, PixelBuffer source, double amount)
    {
        int width = target.Width, soft = Math.Max(2, width / 50);
        int edge = (int)Math.Round(Math.Clamp(amount, 0, 1) * (width + soft)) - soft;
        ForBands(target.Height, width, (from, to) =>
        {
            for (int y = from; y < to; y++)
            {
                byte* t = target.Row(y), s = source.Row(y);
                int solid = Math.Clamp(edge, 0, width);
                Buffer.MemoryCopy(s, t, solid * 4L, solid * 4L);
                for (int x = solid; x < Math.Min(width, edge + soft); x++)
                    MixRow(t + x * 4, s + x * 4, 4, 256 - (x - edge) * 256 / soft);
            }
        });
    }

    // ── BGRA → NV12, what hardware encoders take ────────────────────────────

    /// <summary>
    /// Converts to limited-range NV12 with BT.709 or BT.601 coefficients. Doing it here instead of in
    /// ffmpeg cuts the data piped per frame from 8.3 to 3.1 MB at 1080p.
    /// </summary>
    public static void ToNv12(PixelBuffer source, byte* target, bool bt709)
    {
        int width = source.Width & ~1, height = source.Height & ~1;
        var (kr, kb) = bt709 ? (0.2126, 0.0722) : (0.299, 0.114);
        double kg = 1 - kr - kb;
        const int shift = 15;
        static short Q(double v) => (short)Math.Round(v * (1 << shift));

        const double y1 = 219.0 / 255, c1 = 224.0 / 255;
        short yr = Q(kr * y1), yg = Q(kg * y1), yb = Q(kb * y1);
        short ur = Q(-kr / (2 * (1 - kb)) * c1), ug = Q(-kg / (2 * (1 - kb)) * c1), ub = Q(0.5 * c1);
        short vr = Q(0.5 * c1), vg = Q(-kg / (2 * (1 - kr)) * c1), vb = Q(-kb / (2 * (1 - kr)) * c1);

        byte* lumaPlane = target, chromaPlane = target + (long)width * height;
        ForBands(height, width, (from, to) =>
        {
            for (int y = from; y < to; y += 2)
            {
                byte* row0 = source.Row(y), row1 = source.Row(y + 1);
                LumaRow(row0, lumaPlane + (long)y * width, width, yb, yg, yr);
                LumaRow(row1, lumaPlane + (long)(y + 1) * width, width, yb, yg, yr);
                ChromaRow(row0, row1, chromaPlane + (long)(y / 2) * width, width, ub, ug, ur, vb, vg, vr);
            }
        });
    }

    /// <summary>
    /// The opposite, for BT.709. Each colour sample is repeated over its four pixels, so turning the picture
    /// back with <see cref="ToNv12"/> gives the same values again.
    /// </summary>
    public static void FromNv12(byte[] source, PixelBuffer target)
    {
        int width = target.Width, height = target.Height;
        ForBands(height, width, (from, to) =>
        {
            fixed (byte* data = source)
                for (int y = from; y < to; y++)
                    FromNv12Row(data + (long)y * width, data + (long)height * width + (long)(y / 2) * width, target.Row(y), width);
        });
    }

    private static void FromNv12Row(byte* luma, byte* chroma, byte* output, int width)
    {
        const short ky = 9539, kr = 14686, kgu = 1747, kgv = 4366, kb = 17305; // factors × 2^13
        int x = 0;
        if (Avx2.IsSupported)
        {
            var useU = Vector256.Create((byte)0, 1, 0, 1, 4, 5, 4, 5, 8, 9, 8, 9, 12, 13, 12, 13, 0, 1, 0, 1, 4, 5, 4, 5, 8, 9, 8, 9, 12, 13, 12, 13);
            var useV = Vector256.Create((byte)2, 3, 2, 3, 6, 7, 6, 7, 10, 11, 10, 11, 14, 15, 14, 15, 2, 3, 2, 3, 6, 7, 6, 7, 10, 11, 10, 11, 14, 15, 14, 15);
            var (sixteen, middle, round, zero, full, alpha) = (Vector256.Create((short)16), Vector256.Create((short)128), Vector256.Create((short)16), Vector256<short>.Zero, Vector256.Create((short)255), Vector256.Create(unchecked((short)0xFF00)));
            for (; x <= width - 16; x += 16)
            {
                var y = Avx2.MultiplyHighRoundScale(Avx2.ShiftLeftLogical(Avx2.Subtract(Avx2.ConvertToVector256Int16(luma + x), sixteen), 7), Vector256.Create(ky));
                var uv = Avx2.ShiftLeftLogical(Avx2.Subtract(Avx2.ConvertToVector256Int16(chroma + x), middle), 7).AsByte();
                Vector256<short> u = Avx2.Shuffle(uv, useU).AsInt16(), v = Avx2.Shuffle(uv, useV).AsInt16();

                Vector256<short> Finish(Vector256<short> value) => Avx2.Min(Avx2.Max(Avx2.ShiftRightArithmetic(Avx2.Add(value, round), 5), zero), full);
                var b = Finish(Avx2.Add(y, Avx2.MultiplyHighRoundScale(u, Vector256.Create(kb))));
                var g = Finish(Avx2.Subtract(Avx2.Subtract(y, Avx2.MultiplyHighRoundScale(u, Vector256.Create(kgu))), Avx2.MultiplyHighRoundScale(v, Vector256.Create(kgv))));
                var r = Finish(Avx2.Add(y, Avx2.MultiplyHighRoundScale(v, Vector256.Create(kr))));

                Vector256<short> bg = Avx2.Or(b, Avx2.ShiftLeftLogical(g, 8)), ra = Avx2.Or(r, alpha);
                Vector256<short> lo = Avx2.UnpackLow(bg, ra), hi = Avx2.UnpackHigh(bg, ra);
                Avx.Store(output + x * 4, Avx2.Permute2x128(lo, hi, 0x20).AsByte());
                Avx.Store(output + x * 4 + 32, Avx2.Permute2x128(lo, hi, 0x31).AsByte());
            }
        }

        static int Scaled(int value, int factor) => (value * 128 * factor + 0x4000) >> 15;
        for (; x < width; x++)
        {
            int y = Scaled(luma[x] - 16, ky), u = chroma[x & ~1] - 128, v = chroma[x | 1] - 128;
            byte* o = output + x * 4;
            o[0] = (byte)Math.Clamp((y + Scaled(u, kb) + 16) >> 5, 0, 255);
            o[1] = (byte)Math.Clamp((y - Scaled(u, kgu) - Scaled(v, kgv) + 16) >> 5, 0, 255);
            o[2] = (byte)Math.Clamp((y + Scaled(v, kr) + 16) >> 5, 0, 255);
            o[3] = 255;
        }
    }

    private static void LumaRow(byte* p, byte* luma, int width, short yb, short yg, short yr)
    {
        const int rounding = (16 << 15) + (1 << 14);
        int x = 0;
        if (Avx2.IsSupported)
        {
            var k = Vector256.Create(Vector64.Create(yb, yg, yr, (short)0).AsInt64().ToScalar()).AsInt16();
            var add = Vector256.Create(rounding);
            var order = Vector256.Create(0, 4, 1, 5, 2, 6, 3, 7);
            for (; x <= width - 32; x += 32)
            {
                var a = Avx2.PackSignedSaturate(Luma8(p + x * 4, k, add), Luma8(p + x * 4 + 32, k, add));
                var b = Avx2.PackSignedSaturate(Luma8(p + x * 4 + 64, k, add), Luma8(p + x * 4 + 96, k, add));
                Avx.Store(luma + x, Avx2.PermuteVar8x32(Avx2.PackUnsignedSaturate(a, b).AsInt32(), order).AsByte());
            }
        }
        for (; x < width; x++)
            luma[x] = (byte)((p[x * 4] * yb + p[x * 4 + 1] * yg + p[x * 4 + 2] * yr + rounding) >> 15);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Luma8(byte* p, Vector256<short> k, Vector256<int> add)
    {
        var pixels = Avx.LoadVector256(p);
        var lo = Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(pixels, Vector256<byte>.Zero).AsInt16(), k);
        var hi = Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(pixels, Vector256<byte>.Zero).AsInt16(), k);
        return Avx2.ShiftRightArithmetic(Avx2.Add(Avx2.HorizontalAdd(lo, hi), add), 15);
    }

    private static void ChromaRow(byte* row0, byte* row1, byte* chroma, int width, short ub, short ug, short ur, short vb, short vg, short vr)
    {
        const int rounding = (128 << 15) + (1 << 14);
        int x = 0;
        if (Avx2.IsSupported)
        {
            var ku = Vector256.Create(Vector64.Create(ub, ug, ur, (short)0).AsInt64().ToScalar()).AsInt16();
            var kv = Vector256.Create(Vector64.Create(vb, vg, vr, (short)0).AsInt64().ToScalar()).AsInt16();
            var add = Vector256.Create(rounding);
            var two = Vector256.Create((short)2);
            for (; x <= width - 16; x += 16)
            {
                // Sums of 2×2 blocks in 16 bits, four blocks per register.
                var s0 = Blocks(row0 + x * 4, row1 + x * 4, two);
                var s1 = Blocks(row0 + x * 4 + 32, row1 + x * 4 + 32, two);
                var u = Avx2.ShiftRightArithmetic(Avx2.Add(Avx2.HorizontalAdd(Avx2.MultiplyAddAdjacent(s0, ku), Avx2.MultiplyAddAdjacent(s1, ku)), add), 15);
                var v = Avx2.ShiftRightArithmetic(Avx2.Add(Avx2.HorizontalAdd(Avx2.MultiplyAddAdjacent(s0, kv), Avx2.MultiplyAddAdjacent(s1, kv)), add), 15);
                // u = [u0 u1 u4 u5 | u2 u3 u6 u7]; put it back in order and interleave with v.
                u = Avx2.Permute4x64(u.AsInt64(), 0b11_01_10_00).AsInt32();
                v = Avx2.Permute4x64(v.AsInt64(), 0b11_01_10_00).AsInt32();
                var uv = Avx2.Or(u, Avx2.ShiftLeftLogical(v, 8)).AsInt16();
                var narrow = Avx2.And(uv.AsInt32(), Vector256.Create(0xFFFF));
                var packed = Avx2.Permute4x64(Avx2.PackUnsignedSaturate(narrow, narrow).AsInt64(), 0b11_01_10_00);
                Sse2.Store(chroma + x, packed.GetLower().AsByte());
            }
        }
        for (; x < width; x += 2)
        {
            byte* a = row0 + x * 4, b = row1 + x * 4;
            int blue = (a[0] + a[4] + b[0] + b[4] + 2) >> 2, green = (a[1] + a[5] + b[1] + b[5] + 2) >> 2, red = (a[2] + a[6] + b[2] + b[6] + 2) >> 2;
            chroma[x] = (byte)((blue * ub + green * ug + red * ur + rounding) >> 15);
            chroma[x + 1] = (byte)((blue * vb + green * vg + red * vr + rounding) >> 15);
        }
    }

    /// <summary>Averages of four 2×2 blocks as 16-bit B, G, R, A; blocks 0-1 in the low lane, 2-3 in the high one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Blocks(byte* p0, byte* p1, Vector256<short> two)
    {
        var a = Avx.LoadVector256(p0);
        var b = Avx.LoadVector256(p1);
        var lo = Avx2.Add(Avx2.UnpackLow(a, Vector256<byte>.Zero).AsInt16(), Avx2.UnpackLow(b, Vector256<byte>.Zero).AsInt16());
        var hi = Avx2.Add(Avx2.UnpackHigh(a, Vector256<byte>.Zero).AsInt16(), Avx2.UnpackHigh(b, Vector256<byte>.Zero).AsInt16());
        var left = Avx2.UnpackLow(lo.AsInt64(), hi.AsInt64()).AsInt16();
        var right = Avx2.UnpackHigh(lo.AsInt64(), hi.AsInt64()).AsInt16();
        return Avx2.ShiftRightArithmetic(Avx2.Add(Avx2.Add(left, right), two), 2);
    }
}
