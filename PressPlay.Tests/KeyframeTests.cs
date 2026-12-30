using PressPlay.Models;

namespace PressPlay.Tests;

public class KeyframeTests
{
    [Fact]
    public void Interpolates_between_keys()
    {
        var curve = new KeyframeCurve(new[] { new Keyframe(10, 0), new Keyframe(20, 100) });
        Assert.Equal(0, curve.Evaluate(0, 55));
        Assert.Equal(50, curve.Evaluate(15, 55));
        Assert.Equal(100, curve.Evaluate(30, 55));

        curve.Keys[0].Interpolation = KeyframeInterpolation.Hold;
        Assert.Equal(0, curve.Evaluate(19.9, 55));
        curve.Keys[0].Interpolation = KeyframeInterpolation.Smooth;
        Assert.Equal(50, curve.Evaluate(15, 55), 6);
        Assert.True(curve.Evaluate(11, 55) < 5);
    }

    [Fact]
    public void An_empty_curve_gives_the_static_value() => Assert.Equal(7, new KeyframeCurve().Evaluate(3, 7));

    [Fact]
    public void Two_keys_never_share_a_frame()
    {
        var curve = new KeyframeCurve();
        curve.Set(5, 1);
        curve.Set(9, 2);
        curve.Set(5, 3);
        Assert.Equal(2, curve.Count);
        curve.Move(curve.Keys[0], 9);
        Assert.Single(curve.Keys);
        Assert.Equal(3, curve.Keys[0].Value);
    }

    [Fact]
    public void Animation_stays_with_the_picture_when_a_clip_is_moved_or_trimmed()
    {
        var item = new TrackItem { Position = 100, Start = 50, Length = 100 };
        item.Keyframes[nameof(item.Opacity)] = new KeyframeCurve(new[] { new Keyframe(60, 0), new Keyframe(70, 1) });
        double before = item.Evaluate(nameof(item.Opacity), item.SourceFrameAt(115));

        item.Position = 500;
        Assert.Equal(before, item.Evaluate(nameof(item.Opacity), item.SourceFrameAt(515)));

        // Trim ten frames off the start: position and in-point move together.
        item.Position += 10;
        item.Start += 10;
        Assert.Equal(before, item.Evaluate(nameof(item.Opacity), item.SourceFrameAt(515)));
    }

    [Fact]
    public void Changing_an_animated_value_writes_a_key()
    {
        var item = new TrackItem();
        item.SetAt(nameof(item.Rotation), 10, 0);
        Assert.Equal(10, item.Rotation);
        Assert.False(item.IsAnimated());

        item.Keyframes[nameof(item.Rotation)] = new KeyframeCurve(new[] { new Keyframe(0, 10) });
        item.SetAt(nameof(item.Rotation), 90, 25);
        Assert.Equal(10, item.Rotation);
        Assert.Equal(90, item.Evaluate(nameof(item.Rotation), 25));
    }
}
