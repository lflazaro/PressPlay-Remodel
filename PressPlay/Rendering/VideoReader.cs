using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenCvSharp;
using PressPlay.Models;

namespace PressPlay.Rendering;

/// <summary>
/// Reads the picture that is on screen at a given second of a video file. Pictures are chosen by their
/// timestamp, never by counting, so variable frame rates and sources that don't match the project's rate
/// stay in sync with the sound. Not thread safe.
/// </summary>
public sealed class VideoReader : IDisposable
{
    /// <summary>Matroska rounds timestamps to the millisecond, so "the same moment" needs a little room.</summary>
    private readonly double _epsilon;

    private readonly VideoCapture _capture;
    private readonly double _frameDuration;
    private readonly bool _isVariable;
    private readonly bool _hasTimestamps;

    /// <summary>Reading on is faster than seeking for jumps shorter than this.</summary>
    private readonly double _seekThreshold;

    private readonly Mat _current = new();
    private bool _hasCurrent;
    private double _currentTime = double.NegativeInfinity;

    /// <summary>A picture already decoded but not yet converted: the one after the current one.</summary>
    private bool _hasPending;
    private double _pendingTime;

    private double _lastSeen = double.NegativeInfinity;
    private double _end = double.PositiveInfinity;

    public string Path { get; }

    /// <summary>Second of the picture last returned.</summary>
    public double Position => _currentTime;

    public VideoReader(string path, MediaInfo info)
    {
        Path = path;
        _capture = Open(path);
        _capture.Set(VideoCaptureProperties.OrientationAuto, 0);

        double fps = info.Fps > 0 ? info.Fps : _capture.Fps is > 0 and < 480 ? _capture.Fps : 25;
        _frameDuration = 1 / fps;
        _isVariable = info.IsVariableFrameRate;
        _epsilon = Math.Min(0.0015, _frameDuration / 8);
        _seekThreshold = Math.Max(0.7, 12 * _frameDuration);

        if (_capture.Grab())
        {
            // Some raw streams have no timestamps at all; those are counted.
            double first = _capture.Get(VideoCaptureProperties.PosMsec);
            _hasTimestamps = _capture.Grab() && _capture.Get(VideoCaptureProperties.PosMsec) > first;
            Rewind();
        }
    }

    /// <summary>
    /// Opens a file whatever alphabet its name uses. OpenCvSharp converts names to the system's code page,
    /// which loses most of them, while the FFmpeg underneath expects UTF-8.
    /// </summary>
    internal static VideoCapture Open(string path)
    {
        var capture = new VideoCapture();
        var name = Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path) + '\0');
        if (videoio_VideoCapture_open1(capture.CvPtr, name, (int)VideoCaptureAPIs.FFMPEG, out int opened) == 0 && opened != 0)
            return capture;
        capture.Dispose();
        throw new IOException($"The video can't be opened: {System.IO.Path.GetFileName(path)}");
    }

    [DllImport("OpenCvSharpExtern", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int videoio_VideoCapture_open1(IntPtr capture, byte[] fileName, int api, out int result);

    private void Rewind()
    {
        _capture.Set(VideoCaptureProperties.PosFrames, 0);
        Forget();
    }

    private void Forget()
    {
        _hasPending = false;
        _hasCurrent = false;
        _currentTime = double.NegativeInfinity;
        _lastSeen = double.NegativeInfinity;
    }

    /// <summary>
    /// The picture shown at <paramref name="time"/>, as 8-bit BGR in the file's own size and orientation.
    /// It belongs to the reader and is overwritten by the next call. Null if nothing can be decoded.
    /// </summary>
    public Mat? Read(double time)
    {
        time = Math.Clamp(time, 0, _end);

        if (_hasCurrent && time < _currentTime - _epsilon)
            SeekTo(time);
        else if (_hasCurrent ? time - _lastSeen > _seekThreshold : time > _seekThreshold)
            SeekTo(time);
        else if (!_hasCurrent && _lastSeen > double.NegativeInfinity)
            Rewind();

        Advance(time, mayskip: true);

        if (!_hasCurrent && _lastSeen > double.NegativeInfinity)
        {
            // Skipped too much: the picture that was expected to follow never came. Go back for it.
            SeekTo(Math.Min(time, _end));
            Advance(Math.Min(time, _end), mayskip: false);
        }
        return _hasCurrent ? _current : null;
    }

    private void Advance(double time, bool mayskip)
    {
        while (true)
        {
            if (!_hasPending)
            {
                // With a steady rate there is no need to look ahead to know that nothing else is due yet.
                if (_hasCurrent && !_isVariable && time + _epsilon < _currentTime + _frameDuration)
                    return;
                if (!Grab())
                {
                    if (_lastSeen > double.NegativeInfinity)
                        _end = _lastSeen;
                    return;
                }
            }

            if (_pendingTime > time + _epsilon)
            {
                // It belongs to the future. Show it only if the file starts late and there is nothing before.
                if (!_hasCurrent && !_skipped)
                    Accept();
                return;
            }

            if (mayskip && !_isVariable && _pendingTime + _frameDuration <= time + _epsilon)
            {
                // Another one will replace it at once: it had to be decoded, but converting it would be wasted.
                _hasPending = false;
                _hasCurrent = false;
                _skipped = true;
                continue;
            }

            Accept();
        }
    }

    /// <summary>Pictures have been passed over since the last one that was kept.</summary>
    private bool _skipped;

    private bool Grab()
    {
        if (!_capture.Grab())
            return false;
        double time = _hasTimestamps || _lastSeen == double.NegativeInfinity
            ? _capture.Get(VideoCaptureProperties.PosMsec) / 1000
            : _lastSeen + _frameDuration;
        // Broken timestamps must not send us backwards.
        if (time <= _lastSeen)
            time = _lastSeen + _frameDuration;
        _pendingTime = time;
        _lastSeen = time;
        _hasPending = true;
        return true;
    }

    private void Accept()
    {
        _hasPending = false;
        _skipped = false;
        _hasCurrent = _capture.Retrieve(_current) && !_current.Empty();
        _currentTime = _pendingTime;
    }

    /// <summary>Leaves the next picture to be read at or before <paramref name="time"/>.</summary>
    private void SeekTo(double time)
    {
        // Aim a little early and read forward, then check where we really landed: containers with sparse
        // or misleading indexes can end up past the target.
        double margin = 2 * _frameDuration;
        double rate = _capture.Fps is > 0 and < 1000 ? _capture.Fps : 1 / _frameDuration;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            double target = Math.Max(0, time - margin);
            Forget();
            _skipped = false;
            _capture.Set(VideoCaptureProperties.PosFrames, Math.Floor(target * rate));
            if (Grab() && (_pendingTime <= time + _epsilon || target <= 0))
                return;
            margin = margin * 4 + 0.5;
        }
        Rewind();
        _skipped = false;
    }

    public void Dispose()
    {
        _capture.Dispose();
        _current.Dispose();
    }
}
