using System.Windows;
using System.Windows.Controls;
using PressPlay.Controls;
using PressPlay.Export;
using PressPlay.Icons;
using PressPlay.Models;
using PressPlay.Rendering;
using PressPlay.Themes;

namespace PressPlay.Views.Dialogs;

/// <summary>Defines a destination with any format and any encoder that ffmpeg has.</summary>
public sealed class DeliveryEditor : ChromeWindow
{
    private readonly IReadOnlyList<VideoEncoder> _encoders;
    private readonly StackPanel _page = new() { Margin = new Thickness(24, 14, 18, 14) };
    private readonly TextBlock _problem = Ui.Text("", "Small", Palette.Warn, wraps: true);
    private readonly Button _accept;
    private Delivery _d;

    public Delivery? Result { get; private set; }

    public DeliveryEditor(Delivery? delivery, IReadOnlyList<VideoEncoder> encoders)
    {
        _encoders = encoders;
        _d = delivery ?? new Delivery { Id = "", Name = "My own", Suffix = "OWN", VideoMbps = 8 };
        (Title, Width, Height, IsDialog, ResizeMode, WindowStartupLocation) = ("Export preset", 620, 720, true, ResizeMode.CanResize, WindowStartupLocation.CenterOwner);
        _accept = Ui.Button("Save it", Accept, style: "Primary");
        (_accept.IsDefault, _accept.MinWidth) = (true, 100);
        Content = Dialogs.Page(new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }, _problem, Ui.Button("Cancel", Close).With(b => b.IsCancel = true), _accept);
        Build();
    }

    private void Set(Delivery changed, bool rebuild = false)
    {
        _d = changed;
        if (rebuild) Dispatcher.BeginInvoke(Build);
        Validate();
    }

    private NumberBox Number(double value, double min, double max, double step, Action<double> set, string suffix = "", string? zero = null, int decimals = 0)
    {
        var box = new NumberBox { Minimum = min, Maximum = max, Step = step, Decimals = decimals, Suffix = suffix, Value = value, Width = 110, HorizontalAlignment = HorizontalAlignment.Left };
        if (zero is not null)
        {
            box.Format = v => v <= 0 ? zero : v.ToString(decimals == 0 ? "0" : "0.#") + suffix;
            box.Parse = t => t.Trim().Equals(zero, StringComparison.CurrentCultureIgnoreCase) || t.Trim().Length == 0 ? 0 : double.TryParse(new string(t.Where(c => char.IsDigit(c) || c is '.' or ',').ToArray()), out double v) ? v : null;
        }
        box.Changing += set;
        return box;
    }

    private void Build()
    {
        _page.Children.Clear();
        bool hasVideo = _d.HasVideo;
        void Head(string text) => _page.Children.Add(Ui.Text(text, "Subtitle").Margin(0, _page.Children.Count == 0 ? 0 : 18, 0, 8));
        void Add(FrameworkElement row) => _page.Children.Add(row.Margin(0, 0, 0, 8));

        Head("File");
        Add(Dialogs.Field("Name", Ui.Field(_d.Name, v => Set(_d with { Name = v }), "Name")));
        Add(Dialogs.Field("Suffix", Ui.Field(_d.Suffix, v => Set(_d with { Suffix = string.Concat(v.Where(c => !System.IO.Path.GetInvalidFileNameChars().Contains(c))) }), "STATION"), "Added to the file name"));
        var kinds = Containers.Video.Concat(Containers.Sound).ToList();
        Add(Dialogs.Field("Format", Ui.Choice(kinds, kinds.FirstOrDefault(k => k.Extension == _d.Container), k => Containers.IsSound(k.Extension) ? $"{k.Name} (audio only)" : k.Name, k => ChangeContainer(k.Extension))));

        if (hasVideo)
        {
            Head("Picture");
            // Without a name, whichever is best on each computer.
            var options = new List<(string Encoder, string Codec, string Name)>();
            foreach (var codec in new[] { "h264", "hevc", "av1" }.Where(c => Containers.Accepts(_d.Container, c)))
                options.Add(("", codec, $"{EncoderCatalog.CodecName(codec)} (automatic)"));
            options.AddRange(_encoders.Where(e => Containers.Accepts(_d.Container, e.Codec)).OrderByDescending(e => e.IsHardware).ThenBy(e => e.CodecLabel).Select(e => (e.Name, e.Codec, e.IsHardware ? e.Label : $"{e.CodecLabel} · {e.Name}")));
            var now = options.FirstOrDefault(o => o.Encoder == _d.Encoder && o.Codec == _d.Codec);
            if (now.Name is null) options.Insert(0, now = (_d.Encoder, _d.Codec, _d.Encoder.Length > 0 ? _d.Encoder : EncoderCatalog.CodecName(_d.Codec)));
            Add(Dialogs.Field("Encoder", Ui.Choice(options, now, o => o.Name, o => Set(_d with { Encoder = o.Encoder, Codec = o.Codec })), null));
            Add(Dialogs.Field("Size", Ui.Row(Number(_d.Width, 0, 8192, 2, v => Set(_d with { Width = (int)v }), "", "Auto"), Ui.Text("×", "Label"), Number(_d.Height, 0, 8192, 2, v => Set(_d with { Height = (int)v }), "", "Auto")), "Auto: as the project"));
            Add(Dialogs.Field("Framing", Ui.Choice(Enum.GetValues<ReframeMode>(), _d.Reframe, m => m == ReframeMode.Crop ? "Fill, following each clip's focus" : "Fit, blurred sides", m => Set(_d with { Reframe = m }))));
            Add(Dialogs.Field("Frame rate", Ui.Choice(new double[] { 0 }.Concat(FrameRates.Common), _d.Fps, f => f <= 0 ? "As the project" : FrameRates.ToLabel(f), f => Set(_d with { Fps = f }))));
            Add(Dialogs.Field("", Ui.Check("Interlaced, upper field first", _d.IsInterlaced, v => Set(_d with { IsInterlaced = v }))));
            bool byRate = _d.VideoMbps > 0;
            Add(Dialogs.Field("Weight", Ui.Choice(new[] { true, false }, byRate, b => b ? "Bit rate" : "By quality", b => Set(b ? _d with { VideoMbps = 8 } : _d with { VideoMbps = 0, IsConstantBitRate = false }, rebuild: true))));
            if (byRate)
            {
                Add(Dialogs.Field("Bit rate", Number(_d.VideoMbps, 0.1, 800, 1, v => Set(_d with { VideoMbps = v }), " Mb/s", decimals: 1), "At 1080p25; scaled for other sizes"));
                Add(Dialogs.Field("", Ui.Check("Constant (CBR)", _d.IsConstantBitRate, v => Set(_d with { IsConstantBitRate = v }))));
            }
            else
                Add(Dialogs.Field("Quality", Number(_d.Quality, 1, 51, 1, v => Set(_d with { Quality = (int)v })), "18 near lossless, 28 light"));
            Add(Dialogs.Field("Maximum", Number(_d.MaxMegabytes, 0, 100000, 1, v => Set(_d with { MaxMegabytes = v }), " MB", "No limit")));
            Add(Dialogs.Field("", Ui.Check("Include graphics", _d.IncludeGraphics, v => Set(_d with { IncludeGraphics = v }))));
            Add(Dialogs.Field("Captions", Ui.Choice(new[] { 0, 1, 2 }, _d.IncludeCaptions ? 1 : _d.WriteCaptionFile ? 2 : 0, n => n switch { 1 => "Burned in", 2 => "Separate .srt", _ => "None" }, n => Set(_d with { IncludeCaptions = n == 1, WriteCaptionFile = n == 2 }))));
        }

        Head("Sound");
        Add(Dialogs.Field("Audio", Ui.Choice(Enum.GetValues<SoundVersion>().Where(v => hasVideo || v != SoundVersion.None), _d.Sound, v => v switch { SoundVersion.Full => "Everything", SoundVersion.WithoutVoiceOver => "Without voice-over", _ => "Nothing" }, v => Set(_d with { Sound = v }, rebuild: true))));
        if (_d.HasAudio)
        {
            var codecs = new[] { "aac", "libmp3lame", "ac3", "eac3", "mp2", "libopus", "libvorbis", "flac", "pcm_s16le", "pcm_s24le" }.Where(c => Containers.SoundFor(_d.Container, c) == c).ToList();
            if (!codecs.Contains(_d.AudioCodec)) codecs.Insert(0, _d.AudioCodec);
            Add(Dialogs.Field("Format", Ui.Choice(codecs, _d.AudioCodec, NameOfSound, c => Set(_d with { AudioCodec = c }, rebuild: true))));
            if (!_d.AudioCodec.StartsWith("pcm_", StringComparison.Ordinal) && _d.AudioCodec != "flac")
                Add(Dialogs.Field("Bit rate", Ui.Choice(new[] { 64, 96, 128, 160, 192, 256, 320, 384 }.Append(_d.AudioKbps).Distinct().Order(), _d.AudioKbps, k => $"{k} kb/s", k => Set(_d with { AudioKbps = k }))));
            var targets = new double?[] { -23, -24, -16, -14, null };
            if (!targets.Contains(_d.LoudnessTarget)) targets = targets.Append(_d.LoudnessTarget).ToArray();
            Add(Dialogs.Field("Loudness", Ui.Choice(targets, _d.LoudnessTarget, t => t switch { null => "As mixed", -23 => "−23 LUFS (EBU R128)", -24 => "−24 LUFS (ATSC A/85)", -16 => "−16 LUFS (web, podcast)", -14 => "−14 LUFS (social media)", _ => $"{t} LUFS" }, t => Set(_d with { LoudnessTarget = t }))));
        }

        Head("Advanced");
        Add(Dialogs.Field("Maximum length", Number(_d.MaxSeconds, 0, 36000, 5, v => Set(_d with { MaxSeconds = v }), " s", "None"), "Warns if the story is longer"));
        Add(Dialogs.Field("FFmpeg options", Ui.Field(_d.ExtraArguments, v => Set(_d with { ExtraArguments = v }), "-g 50 -metadata comment=…"), "Applied last"));
        Validate();
    }

    private void ChangeContainer(string extension)
    {
        bool isSound = Containers.IsSound(extension);
        var changed = _d with { Container = extension, AudioCodec = Containers.SoundFor(extension, _d.AudioCodec) };
        if (isSound) changed = changed with { Codec = "", Encoder = "", Sound = changed.Sound == SoundVersion.None ? SoundVersion.Full : changed.Sound };
        else if (!Containers.Accepts(extension, changed.Codec))
        {
            // The usual one of each kind of file.
            var codec = extension switch { "webm" => "vp9", "mxf" => "mpeg2video", "gif" => "gif", "avi" => "mpeg4", _ => "h264" };
            changed = changed with { Codec = codec, Encoder = codec is "h264" ? "" : _encoders.FirstOrDefault(e => e.Codec == codec && !e.IsHardware)?.Name ?? "" };
            if (codec == "gif") changed = changed with { Sound = SoundVersion.None, VideoMbps = 0, Width = changed.Width > 0 ? changed.Width : 640, Height = 0 };
        }
        Set(changed, rebuild: true);
    }

    private static string NameOfSound(string codec) => codec switch
    {
        "aac" => "AAC", "libmp3lame" => "MP3", "ac3" => "Dolby Digital (AC-3)", "eac3" => "Dolby Digital Plus", "mp2" => "MP2", "libopus" => "Opus", "libvorbis" => "Vorbis", "flac" => "FLAC, without loss",
        "pcm_s16le" => "Uncompressed, 16 bits", "pcm_s24le" => "Uncompressed, 24 bits", _ => codec
    };

    private void Validate()
    {
        _problem.Text = _d.Name.Trim().Length == 0 ? "Name required" : _d.HasVideo && _encoders.Count > 0 && _d.Encoder.Length > 0 && _encoders.All(e => e.Name != _d.Encoder) ? "Encoder not available" : "";
        _accept.IsEnabled = _problem.Text.Length == 0;
    }

    private void Accept()
    {
        Result = _d with { Id = _d.Id.StartsWith("own-", StringComparison.Ordinal) ? _d.Id : $"own-{Guid.NewGuid():N}", Name = _d.Name.Trim(), Group = DeliveryGroup.Custom, Description = Describe(_d) };
        Close();
    }

    internal static string Describe(Delivery d)
    {
        var parts = new List<string> { d.Container.ToUpperInvariant() };
        if (d.HasVideo)
        {
            parts.Add(d.Encoder.Length > 0 ? $"{EncoderCatalog.CodecName(d.Codec)} ({d.Encoder})" : EncoderCatalog.CodecName(d.Codec));
            parts.Add(d is { Width: 0, Height: 0 } ? "project size" : d.Width == 0 ? $"{d.Height} lines" : d.Height == 0 ? $"{d.Width} wide" : $"{d.Width}×{d.Height}");
            parts.Add(d.VideoMbps > 0 ? $"{d.VideoMbps:0.#} Mb/s" : $"quality {d.Quality}");
        }
        if (d.HasAudio && d.LoudnessTarget is { } loudness) parts.Add($"{loudness:0} LUFS".Replace('-', '−'));
        return string.Join(" · ", parts);
    }
}
