namespace PressPlay.Playback;

/// <summary>
/// An uninterrupted stretch of playback. Everything in it, picture and sound, is a function of the seconds
/// passed since it started, so nothing can drift apart.
/// </summary>
internal sealed class PlaybackRun(double startFrame, double rate, double fps, double? loopStart = null, double? loopEnd = null)
{
    private static int _ids;

    public int Id { get; } = Interlocked.Increment(ref _ids);
    public double StartFrame => startFrame;
    public double Rate => rate;
    public double Fps => fps;
    public bool IsLooping => loopStart < loopEnd && rate > 0;

    /// <summary>Position after some seconds. Not limited to the programme.</summary>
    public double FrameAt(double seconds)
    {
        double frame = startFrame + seconds * rate * fps;
        if (IsLooping && frame >= loopEnd!.Value && startFrame < loopEnd.Value)
            frame = loopStart!.Value + (frame - loopEnd.Value) % (loopEnd.Value - loopStart.Value);
        return frame;
    }

    /// <summary>Frames to advance per picture: at 4× there is no point in drawing the ones in between.</summary>
    public int Step => Math.Max(1, (int)Math.Round(Math.Abs(rate) * fps / 60));

    /// <summary>Seconds between pictures.</summary>
    public double Interval => Step / (Math.Abs(rate) * fps);
}
