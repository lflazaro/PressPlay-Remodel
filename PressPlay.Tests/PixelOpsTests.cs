using System.Windows.Media;
using PressPlay.Effects;
using PressPlay.Models;
using PressPlay.Rendering;

namespace PressPlay.Tests;

public unsafe class PixelOpsTests
{
    /// <summary>Random colours. The odd width makes every loop use both its fast and its slow half.</summary>
    private static PixelBuffer Noise(int width = 93, int height = 38, bool opaque = true, int seed = 5)
    {
        var random = new Random(seed);
        var buffer = PixelBuffer.Rent(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int a = opaque ? 255 : random.Next(256);
                byte* p = buffer.Row(y) + x * 4;
                for (int c = 0; c < 3; c++)
                    p[c] = (byte)(random.Next(256) * a / 255);
                p[3] = (byte)a;
            }
        buffer.IsOpaque = opaque;
        return buffer;
    }

    private static PixelBuffer Flat(byte r, byte g, byte b, int width = 40, int height = 20)
    {
        var buffer = PixelBuffer.Rent(width, height);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                *(uint*)(buffer.Row(y) + x * 4) = 0xFF000000u | (uint)(r << 16 | g << 8 | b);
        buffer.IsOpaque = true;
        return buffer;
    }

    private static (int R, int G, int B, int A) At(PixelBuffer buffer, int x, int y)
    {
        byte* p = buffer.Row(y) + x * 4;
        return (p[2], p[1], p[0], p[3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Colour_matrix_matches_the_formula(bool opaque)
    {
        var m = new ColorMatrix(1.2, -0.1, 0.05, 10, 0.02, 0.9, 0.1, -7, -0.2, 0.3, 1.1, 3);
        using var before = Noise(opaque: opaque);
        using var after = PixelBuffer.Rent(before.Width, before.Height);
        before.CopyTo(after);
        PixelOps.ApplyMatrix(after, m);

        for (int y = 0; y < before.Height; y++)
            for (int x = 0; x < before.Width; x++)
            {
                var (r, g, b, a) = At(before, x, y);
                var actual = At(after, x, y);
                double k = a / 255.0;
                Assert.InRange(actual.R - Math.Clamp(m.RR * r + m.RG * g + m.RB * b + m.R0 * k, 0, a), -1, 1);
                Assert.InRange(actual.G - Math.Clamp(m.GR * r + m.GG * g + m.GB * b + m.G0 * k, 0, a), -1, 1);
                Assert.InRange(actual.B - Math.Clamp(m.BR * r + m.BG * g + m.BB * b + m.B0 * k, 0, a), -1, 1);
                Assert.Equal(a, actual.A);
            }
    }

    [Fact]
    public void Matrices_combine_in_order()
    {
        var a = new ColorMatrix(1.2, -0.1, 0.05, 10, 0.02, 0.9, 0.1, -7, -0.2, 0.3, 1.1, 3);
        var b = ColorMatrix.Scale(0.5, 0.8, 1.5);
        var both = a.Then(b);
        Assert.Equal(0.5 * 1.2, both.RR, 9);
        Assert.Equal(0.8 * -7, both.G0, 9);
        Assert.Equal(1.5 * 0.3, both.BG, 9);
        Assert.True(ColorMatrix.Identity.Then(ColorMatrix.Identity).IsIdentity);
    }

    [Fact]
    public void Neutral_correction_changes_nothing_and_grey_stays_grey()
    {
        Assert.True(ColorMatrix.From(new ColorCorrectionEffect()).IsIdentity);
        foreach (var effect in new[] { new ColorCorrectionEffect { Saturation = 2.5 }, new ColorCorrectionEffect { Contrast = 1.6 }, new ColorCorrectionEffect { Saturation = 0 } })
        {
            using var grey = Flat(128, 128, 128);
            PixelOps.ApplyMatrix(grey, ColorMatrix.From(effect));
            var p = At(grey, 7, 7);
            Assert.InRange(p.R, 127, 129);
            Assert.Equal(p.R, p.G);
            Assert.Equal(p.G, p.B);
        }
    }

    [Fact]
    public void Colour_controls_go_the_way_their_name_says()
    {
        (int R, int G, int B, int A) Apply(ColorCorrectionEffect effect)
        {
            using var picture = Flat(150, 100, 60);
            PixelOps.ApplyMatrix(picture, ColorMatrix.From(effect));
            PixelOps.ApplyGamma(picture, effect.Gamma);
            return At(picture, 3, 3);
        }
        Assert.Equal((180, 130, 90, 255), Apply(new ColorCorrectionEffect { Brightness = 30 }));
        var warm = Apply(new ColorCorrectionEffect { Temperature = 60 });
        Assert.True(warm.R > 150 && warm.B < 60);
        var magenta = Apply(new ColorCorrectionEffect { Tint = 60 });
        Assert.True(magenta.G < 100 && magenta.R > 150);
        var mono = Apply(new ColorCorrectionEffect { Saturation = 0 });
        Assert.True(mono.R == mono.G && mono.G == mono.B);
        Assert.True(Apply(new ColorCorrectionEffect { Gamma = 0.6 }).G > 100);
        Assert.True(Apply(new ColorCorrectionEffect { TintColor = Color.FromRgb(255, 0, 0) }).B < 5);
    }

    [Fact]
    public void Chroma_key_removes_the_background_and_keeps_the_presenter()
    {
        (int R, int G, int B, int A) Key(byte r, byte g, byte b, ChromaKeyEffect? effect = null)
        {
            using var picture = Flat(r, g, b);
            PixelOps.ChromaKey(picture, effect ?? new ChromaKeyEffect());
            Assert.Equal(At(picture, 0, 0), At(picture, 39, 19));
            return At(picture, 0, 0);
        }

        // Evenly lit, shadowed and washed-out green.
        Assert.Equal(0, Key(0, 177, 64).A);
        Assert.InRange(Key(10, 130, 50).A, 0, 12);
        Assert.InRange(Key(40, 200, 90).A, 0, 12);
        // Skin tones, a white shirt, a dark suit, a red tie, blue jeans, black hair.
        foreach (var (r, g, b) in new[] { (224, 172, 140), (141, 85, 60), (70, 42, 30), (245, 245, 245), (30, 32, 40), (180, 20, 30), (50, 70, 130), (8, 8, 9) })
        {
            var kept = Key((byte)r, (byte)g, (byte)b);
            Assert.Equal(255, kept.A);
            Assert.InRange(kept.R - r, -2, 2);
            Assert.InRange(kept.G - g, -2, 2);
        }
        // Green light bouncing on a white shirt goes back to neutral instead of turning transparent.
        var spill = Key(200, 235, 205);
        Assert.InRange(spill.A, 230, 255);
        Assert.True(spill.G - spill.R < 25, $"{spill}");

        // Blue screens work the same.
        var blue = new ChromaKeyEffect { KeyColor = Color.FromRgb(20, 60, 200) };
        Assert.Equal(0, Key(20, 60, 200, blue).A);
        Assert.Equal(255, Key(224, 172, 140, blue).A);

        // A grey key colour must not make the picture vanish.
        Assert.Equal(255, Key(224, 172, 140, new ChromaKeyEffect { KeyColor = Colors.Gray }).A);
    }

    [Fact]
    public void Chroma_key_fast_and_slow_paths_agree()
    {
        using var wide = Noise(96, 4);
        using var single = PixelBuffer.Rent(1, 4);
        var effect = new ChromaKeyEffect { Tolerance = 0.6, Softness = 0.7 };
        var expected = new List<(int, int, int, int)>();
        for (int x = 0; x < 96; x++)
        {
            for (int y = 0; y < 4; y++)
                *(uint*)single.Row(y) = *(uint*)(wide.Row(y) + x * 4);
            PixelOps.ChromaKey(single, effect);
            expected.Add(At(single, 0, 2));
        }
        PixelOps.ChromaKey(wide, effect);
        for (int x = 0; x < 96; x++)
        {
            var (r, g, b, a) = At(wide, x, 2);
            Assert.InRange(r - expected[x].Item1, -1, 1);
            Assert.InRange(g - expected[x].Item2, -1, 1);
            Assert.InRange(b - expected[x].Item3, -1, 1);
            Assert.InRange(a - expected[x].Item4, -1, 1);
        }
    }

    [Fact]
    public void Tolerance_and_softness_widen_the_key()
    {
        int Alpha(double tolerance, double softness)
        {
            using var picture = Flat(110, 170, 120);
            PixelOps.ChromaKey(picture, new ChromaKeyEffect { Tolerance = tolerance, Softness = softness });
            return At(picture, 0, 0).A;
        }
        Assert.True(Alpha(0.9, 0.2) < Alpha(0.5, 0.2));
        Assert.True(Alpha(0.5, 0.2) < Alpha(0.1, 0.2) || Alpha(0.1, 0.2) == 255);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nv12_matches_the_standard(bool bt709)
    {
        const int w = 70, h = 36;
        using var picture = Noise(w, h);
        var planes = new byte[w * h * 3 / 2];
        fixed (byte* p = planes)
            PixelOps.ToNv12(picture, p, bt709);

        var (kr, kb) = bt709 ? (0.2126, 0.0722) : (0.299, 0.114);
        double Luma(double r, double g, double b) => kr * r + (1 - kr - kb) * g + kb * b;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (r, g, b, _) = At(picture, x, y);
                Assert.InRange(planes[y * w + x] - (16 + 219 / 255.0 * Luma(r, g, b)), -1, 1);
            }
        for (int y = 0; y < h; y += 2)
            for (int x = 0; x < w; x += 2)
            {
                double r = 0, g = 0, b = 0;
                foreach (var (dx, dy) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) })
                {
                    var q = At(picture, x + dx, y + dy);
                    r += q.R / 4.0;
                    g += q.G / 4.0;
                    b += q.B / 4.0;
                }
                double luma = Luma(r, g, b);
                int at = w * h + y / 2 * w + x;
                Assert.InRange(planes[at] - (128 + 224 / 255.0 * (b - luma) / (2 * (1 - kb))), -1.6, 1.6);
                Assert.InRange(planes[at + 1] - (128 + 224 / 255.0 * (r - luma) / (2 * (1 - kr))), -1.6, 1.6);
            }
    }

    [Fact]
    public void Mixing_is_linear()
    {
        using var a = Noise(seed: 1);
        using var b = Noise(seed: 2);
        using var mixed = PixelBuffer.Rent(a.Width, a.Height);
        foreach (double t in new[] { 0, 0.25, 0.5, 1 })
        {
            a.CopyTo(mixed);
            PixelOps.Mix(mixed, b, t);
            for (int x = 0; x < a.Width; x++)
                Assert.InRange(At(mixed, x, 9).G - (At(a, x, 9).G * (1 - t) + At(b, x, 9).G * t), -1, 1);
        }
    }

    [Fact]
    public void A_wipe_runs_from_left_to_right()
    {
        using var target = Flat(0, 0, 0, 200, 10);
        using var source = Flat(255, 255, 255, 200, 10);
        PixelOps.Wipe(target, source, 0.5);
        Assert.Equal(255, At(target, 80, 5).R);
        Assert.Equal(0, At(target, 120, 5).R);
        PixelOps.Wipe(target, source, 1);
        Assert.Equal(255, At(target, 199, 5).R);
    }

    [Theory]
    [InlineData(MaskMode.Pixelate)]
    [InlineData(MaskMode.Blur)]
    [InlineData(MaskMode.Solid)]
    public void A_masked_face_cannot_be_recognised_and_the_rest_is_untouched(MaskMode mode)
    {
        // Fine detail everywhere: alternating black and white pixels.
        using var picture = PixelBuffer.Rent(320, 180);
        for (int y = 0; y < 180; y++)
            for (int x = 0; x < 320; x++)
                *(uint*)(picture.Row(y) + x * 4) = (x + y) % 2 == 0 ? 0xFFFFFFFF : 0xFF000000;
        picture.IsOpaque = true;

        var item = new TrackItem { Effects = { new IdentityMaskEffect { Mode = mode, Strength = 0, CenterX = 0.5, CenterY = 0.5, Width = 0.3, Height = 0.5 } } };
        using var result = EffectRenderer.Apply(picture.AddReference(), item, 0);

        // Inside, neighbouring pixels are practically equal; outside, nothing has changed.
        for (int y = 70; y < 110; y++)
            for (int x = 140; x < 180; x++)
                Assert.InRange(At(result, x, y).G - At(result, x + 1, y).G, -24, 24);
        Assert.Equal(At(picture, 10, 10), At(result, 10, 10));
        Assert.Equal(At(picture, 300, 170), At(result, 300, 170));
        // The original belongs to the cache and must stay intact.
        Assert.NotEqual(At(picture, 160, 90), At(picture, 161, 90));
    }

    [Fact]
    public void An_inverted_mask_hides_everything_else()
    {
        using var picture = Flat(200, 100, 50, 320, 180);
        var item = new TrackItem { Effects = { new IdentityMaskEffect { Mode = MaskMode.Solid, Invert = true, CenterX = 0.5, CenterY = 0.5, Width = 0.3, Height = 0.5 } } };
        using var result = EffectRenderer.Apply(picture.AddReference(), item, 0);
        Assert.Equal((200, 100, 50, 255), At(result, 160, 90));
        Assert.True(At(result, 5, 5).R < 60);
    }

    [Fact]
    public void A_mask_follows_its_motion_track()
    {
        var mask = new IdentityMaskEffect { Mode = MaskMode.Solid, Track = { new(0, 0.2, 0.5, 0.2, 0.3), new(100, 0.8, 0.5, 0.2, 0.3) } };
        var item = new TrackItem { Effects = { mask } };
        foreach (var (frame, hidden, visible) in new[] { (0, 64, 256), (50, 160, 40), (100, 256, 64), (500, 256, 64) })
        {
            using var picture = Flat(200, 200, 200, 320, 180);
            using var result = EffectRenderer.Apply(picture.AddReference(), item, frame);
            Assert.True(At(result, hidden, 90).R < 60);
            Assert.Equal(200, At(result, visible, 90).R);
        }
    }

    [Fact]
    public void Key_colour_is_found_at_the_edges()
    {
        using var picture = Flat(20, 170, 70, 320, 180);
        for (int y = 40; y < 180; y++)
            for (int x = 100; x < 220; x++)
                *(uint*)(picture.Row(y) + x * 4) = 0xFFC09070;
        var found = EffectRenderer.DetectKeyColor(picture)!.Value;
        Assert.InRange(found.R, 18, 22);
        Assert.InRange(found.G, 168, 172);
        using var office = Flat(120, 118, 115, 320, 180);
        Assert.Null(EffectRenderer.DetectKeyColor(office));
    }
}
