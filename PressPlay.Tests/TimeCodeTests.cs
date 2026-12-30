using PressPlay.Models;

namespace PressPlay.Tests;

public class TimeCodeTests
{
    [Theory]
    [InlineData(0, 25, "00:00:00:00")]
    [InlineData(24, 25, "00:00:00:24")]
    [InlineData(25, 25, "00:00:01:00")]
    [InlineData(90000, 25, "01:00:00:00")]
    [InlineData(-30, 25, "-00:00:01:05")]
    // SMPTE drop-frame: numbers 0 and 1 are skipped every minute except every tenth one.
    [InlineData(1799, 29.97, "00:00:59;29")]
    [InlineData(1800, 29.97, "00:01:00;02")]
    [InlineData(17982, 29.97, "00:10:00;00")]
    [InlineData(107892, 29.97, "01:00:00;00")]
    [InlineData(3600, 59.94, "00:01:00;04")]
    // 23.976 has no drop-frame variant.
    [InlineData(24, 23.976, "00:00:01:00")]
    public void Formats_like_a_broadcast_machine(int frames, double fps, string expected) =>
        Assert.Equal(expected, TimeCode.Format(frames, fps));

    [Theory]
    [InlineData(25)]
    [InlineData(29.97)]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(59.94)]
    [InlineData(23.976)]
    public void Everything_it_writes_it_can_read_back(double fps)
    {
        for (int frame = 0; frame < 200_000; frame += 37)
        {
            Assert.True(TimeCode.TryParse(TimeCode.Format(frame, fps), fps, out int parsed));
            Assert.Equal(frame, parsed);
        }
    }

    [Theory]
    [InlineData("00:00:10:15", 265)]
    [InlineData("1015", 265)]
    [InlineData("2:15", 3375)]
    [InlineData("0:02:15", 3375)]
    [InlineData("12.5s", 313)]
    [InlineData("12,5", 313)]
    [InlineData(" 7 ", 7)]
    [InlineData("-1:00", -1500)]
    public void Reads_what_people_type(string text, int expected)
    {
        Assert.True(TimeCode.TryParse(text, 25, out int frames));
        Assert.Equal(expected, frames);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("1:2:3:4:5")]
    [InlineData("--")]
    [InlineData("123456789")]
    public void Rejects_nonsense(string? text) => Assert.False(TimeCode.TryParse(text, 25, out _));

    [Fact]
    public void Ntsc_rates_do_not_drift()
    {
        // An hour of 29.97 is 107,892 frames. Dividing by the rounded 29.97 ends 3.6 ms off per hour, and
        // by a truncated 29 (as the old exporter did) almost two minutes.
        Assert.Equal(3600, FrameRates.ToSeconds(107892, 29.97), 2);
        Assert.Equal((30000, 1001), FrameRates.ToRational(29.97));
        Assert.Equal((24000, 1001), FrameRates.ToRational(23.976));
        Assert.Equal((25, 1), FrameRates.ToRational(25));
        Assert.Equal("60000/1001", FrameRates.ToFfmpeg(59.94));
        Assert.Equal((25, 1), FrameRates.ToRational(double.NaN));
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(59.6, "1:00")]
    [InlineData(135, "2:15")]
    [InlineData(3725, "1:02:05")]
    [InlineData(-12, "-0:12")]
    [InlineData(-0.2, "0:00")]
    public void Short_durations(double seconds, string expected) => Assert.Equal(expected, TimeCode.FormatShort(seconds));
}

public class LengthTests
{
    [Theory]
    [InlineData("1:30", 90)]
    [InlineData("90", 90)]
    [InlineData(" 90 s ", 90)]
    [InlineData("45 sec.", 45)]
    [InlineData("1.5 min", 90)]
    [InlineData("1,5m", 90)]
    [InlineData("2'", 120)]
    [InlineData("1:02:03", 3723)]
    [InlineData("", 0)]
    [InlineData("free", 0)]
    [InlineData(null, 0)]
    public void Lengths_are_read_as_people_write_them(string? text, double seconds)
    {
        Assert.True(TimeCode.TryParseLength(text, out double read));
        Assert.Equal(seconds, read, 6);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("1:xx")]
    [InlineData("1:2:3:4")]
    [InlineData("two minutes")]
    public void What_is_not_a_length_is_refused(string text) => Assert.False(TimeCode.TryParseLength(text, out _));
}
