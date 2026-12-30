using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using PressPlay.Common;
using PressPlay.Controls;
using PressPlay.Editing;
using PressPlay.Export;
using PressPlay.Icons;
using PressPlay.Media;
using PressPlay.Models;
using PressPlay.Recording;
using PressPlay.Rendering;
using PressPlay.Themes;
using PressPlay.Views.Panels;

namespace PressPlay.Views.Dialogs;

/// <summary>
/// Records stand-ups and statements with a webcam or with a phone used as a camera. The text of the rundown goes up
/// next to the lens while it is being read. What is worth keeping ends up in the project.
/// </summary>
public sealed class CameraDialog : ChromeWindow
{
    private enum Stage { Opening, Ready, Counting, Recording, Saving, Nothing }

    private sealed class Take(string file, MediaInfo info, ImageSource? picture)
    {
        public string File { get; } = file;
        public MediaInfo Info { get; } = info;
        public ImageSource? Picture { get; } = picture;
        public bool IsWanted { get; set; } = true;
    }

    private readonly EditorSession _session;
    private readonly ICaptureDevices _devices;
    private readonly CameraRecorder _recorder = new();
    private readonly WriteableBitmap _picture = new(CameraRecorder.PreviewWidth, CameraRecorder.PreviewHeight, 96, 96, PixelFormats.Bgr32, null);
    private readonly Image _view;
    private readonly Prompter _prompter = new() { IsHitTestVisible = false };
    private readonly Border _promptArea;
    private readonly TextBlock _message = Ui.Text("", "Label", wraps: true), _count = new() { FontFamily = Palette.Body, FontSize = 190, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    private readonly TextBlock _clock = Ui.Text("", "Figures", Brushes.White), _summary = Ui.Text("", "Small", wraps: true);
    private readonly Border _onAir, _frame;
    private readonly StackPanel _help;
    private readonly ComboBox _cameras = new(), _modes = new(), _microphones = new(), _texts = new(), _countdown;
    private readonly MicrophoneMeter _meter = new() { Height = 14 };
    private readonly StackPanel _takeList = new();
    private readonly Button _record, _done;
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly List<Take> _takes = new();
    private IDisposable? _awake;
    private Stage _stage = Stage.Opening;
    private bool _isFilling, _isShowing, _isClosing, _mayClose;

    /// <summary>Files to bring to the project.</summary>
    public List<string> Recordings { get; } = new();

    private AppSettings Settings => _session.Settings;

    /// <param name="devices">Cameras to choose from; tests use ones that aren't real.</param>
    public CameraDialog(EditorSession session, ICaptureDevices? devices = null)
    {
        (_session, _devices) = (session, devices ?? new DirectShowDevices());
        (Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation, IsDialog) = ("Record from camera", 1130, 700, 860, 560, WindowStartupLocation.CenterOwner, true);

        // People expect to see themselves as in a mirror. The recording isn't turned around.
        _view = new Image { Source = _picture, Stretch = Stretch.Uniform, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(-1, 1), Visibility = Visibility.Hidden };
        (_count.HorizontalAlignment, _count.VerticalAlignment, _count.Visibility) = (HorizontalAlignment.Center, VerticalAlignment.Center, Visibility.Collapsed);
        _count.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 0, Opacity = 0.8 };
        _promptArea = new Border { VerticalAlignment = VerticalAlignment.Top, Background = new LinearGradientBrush(Color.FromArgb(0xD8, 0, 0, 0), Color.FromArgb(0x70, 0, 0, 0), 90), Child = _prompter, Visibility = Visibility.Collapsed };
        _prompter.WordsPerMinute = session.Project.Story.WordsPerMinute;
        (_clock.FontSize, _clock.VerticalAlignment) = (16, VerticalAlignment.Center);
        _onAir = new Plate
        {
            Kind = PlateKind.Record, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 4, 11, 6), Margin = new Thickness(0, 0, 0, 14), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed, Child = Ui.Row(new Ellipse { Width = 10, Height = 10, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center }, _clock)
        };
        _message.TextAlignment = TextAlignment.Center;
        _help = Ui.Column(12, _message, Ui.Button("Look again", () => _ = FindAsync(), IconKind.Refresh).With(b => b.HorizontalAlignment = HorizontalAlignment.Center));
        (_help.MaxWidth, _help.HorizontalAlignment, _help.VerticalAlignment) = (420, HorizontalAlignment.Center, VerticalAlignment.Center);
        _frame = new Border { Background = Brushes.Black, BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(2), Child = new Grid { ClipToBounds = true, Children = { _view, _promptArea, _count, _onAir, _help } } };
        _frame.SizeChanged += (_, _) => PlacePrompter();

        var side = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        void Named(string name, FrameworkElement control)
        {
            System.Windows.Automation.AutomationProperties.SetName(control, name);
            side.Children.Add(Ui.Text(name, "Label", margin: new Thickness(0, side.Children.Count == 0 ? 0 : 12, 0, 4)));
            side.Children.Add(control);
        }
        Named("Camera", _cameras);
        Named("Size", _modes);
        Named("Microphone", _microphones);
        side.Children.Add(_meter.Margin(0, 7, 0, 0));
        Named("Script", _texts);
        _countdown = Ui.Choice(new[] { 0, 1, 2, 3, 5, 10 }, Settings.CountdownSeconds, n => n switch { 0 => "No countdown", 1 => "1 second", _ => $"{n} seconds" }, n => Settings.CountdownSeconds = n);
        Named("Countdown", _countdown);
        side.Children.Add(Ui.Text("Takes", "Subtitle", margin: new Thickness(0, 20, 0, 6)));
        side.Children.Add(_takeList);

        _cameras.SelectionChanged += (_, _) => { if (!_isFilling) _ = ChooseCameraAsync(); };
        _modes.SelectionChanged += (_, _) => { if (!_isFilling) _ = OpenAsync(); };
        _microphones.SelectionChanged += (_, _) => { if (!_isFilling) _ = OpenAsync(); };
        _texts.SelectionChanged += (_, _) => { if (!_isFilling) ShowText(); };

        _record = Ui.Button("Record", () => _ = ToggleAsync(), IconKind.Record, "Record", "Space");
        (_record.MinWidth, _record.Focusable) = (124, false);
        _done = Ui.Button("Close", Close);
        var body = Ui.Columns("*,268", _frame, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = side });
        body.Margin = new Thickness(18, 14, 18, 14);
        Content = Dialogs.Page(body, _summary, _done, _record);

        _recorder.Advanced += () =>
        {
            // One at a time: if the window can't keep up it skips pictures instead of falling behind.
            if (_isShowing)
                return;
            _isShowing = true;
            Dispatcher.BeginInvoke(ShowPicture, DispatcherPriority.Render);
        };
        _recorder.Failed += reason => Dispatcher.BeginInvoke(() => _ = StopByItselfAsync(reason));
        _ticker.Tick += (_, _) => _meter.Show(_recorder.TakePeak());
        ListTexts();
        ShowTakes();
        SetStage(Stage.Opening, "Looking for cameras…");
        Loaded += (_, _) =>
        {
            _ticker.Start();
            _ = FindAsync();
        };
        Closed += (_, _) =>
        {
            _ticker.Stop();
            _recorder.Dispose();
            _awake?.Dispose();
            Settings.Save();
        };
    }

    private void SetStage(Stage stage, string message = "")
    {
        _stage = stage;
        _message.Text = message;
        _help.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ((UIElement)_help.Children[1]).Visibility = stage == Stage.Nothing ? Visibility.Visible : Visibility.Collapsed;
        bool isBusy = stage is Stage.Counting or Stage.Recording or Stage.Saving;
        _view.Visibility = stage is Stage.Ready or Stage.Counting or Stage.Recording ? Visibility.Visible : Visibility.Hidden;
        _count.Visibility = stage == Stage.Counting ? Visibility.Visible : Visibility.Collapsed;
        _onAir.Visibility = stage == Stage.Recording ? Visibility.Visible : Visibility.Collapsed;
        _frame.BorderBrush = stage == Stage.Recording ? Palette.Tally : Palette.LineStrong;
        foreach (var control in new Control[] { _cameras, _modes, _microphones, _texts, _countdown, _done }) control.IsEnabled = !isBusy;
        _record.IsEnabled = stage is Stage.Ready or Stage.Counting or Stage.Recording;
        _record.Content = stage switch { Stage.Counting => "Cancel", Stage.Recording => "Stop", Stage.Saving => "Saving…", _ => _takes.Count > 0 ? "Another take" : "Record" };
        Look.SetIcon(_record, isBusy ? IconKind.Stop : IconKind.Record);
        if (isBusy && stage != Stage.Saving) _awake ??= Awake.Keep();
        else
        {
            _awake?.Dispose();
            _awake = null;
        }
    }

    // ── Cameras ─────────────────────────────────────────────────────────────

    private CaptureDevice? Camera => _cameras.SelectedItem as CaptureDevice;
    private CameraMode? Mode => (_modes.SelectedItem as ComboBoxItem)?.Tag as CameraMode;
    private CaptureDevice? Sound => (_microphones.SelectedItem as ComboBoxItem)?.Tag as CaptureDevice;

    private async Task FindAsync()
    {
        SetStage(Stage.Opening, "Looking for cameras…");
        IReadOnlyList<CaptureDevice> found;
        try
        {
            found = await _devices.ListAsync();
        }
        catch (Exception ex) when (ex is FFmpegException or System.ComponentModel.Win32Exception or IOException)
        {
            SetStage(Stage.Nothing, ex.Message);
            return;
        }
        if (_isClosing)
            return;
        _isFilling = true;
        _cameras.DisplayMemberPath = nameof(CaptureDevice.Name);
        _cameras.ItemsSource = found.Where(d => d.IsCamera).ToList();
        _cameras.SelectedItem = found.FirstOrDefault(d => d.IsCamera && d.Id == Settings.Camera) ?? found.FirstOrDefault(d => d.IsCamera);
        _microphones.Items.Clear();
        foreach (var microphone in found.Where(d => !d.IsCamera)) _microphones.Items.Add(new ComboBoxItem { Content = microphone.Name, Tag = microphone });
        _microphones.Items.Add(new ComboBoxItem { Content = "No sound" });
        // The one of the voice-over panel, or the one Windows uses for calls.
        var known = VoiceRecorder.Microphones();
        var usual = (known.FirstOrDefault(m => m.Id == Settings.Microphone) ?? known.FirstOrDefault(m => m.IsDefault))?.Name ?? "";
        _microphones.SelectedItem = _microphones.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag is CaptureDevice d && IsSame(d.Name, usual)) ?? _microphones.Items[0];
        _isFilling = false;
        if (Camera is null) SetStage(Stage.Nothing, "No camera found");
        else await ChooseCameraAsync();
    }

    /// <summary>Some drivers cut the name after 31 letters.</summary>
    internal static bool IsSame(string one, string other) =>
        one.Length > 0 && other.Length > 0 && (one.Equals(other, StringComparison.OrdinalIgnoreCase) || Math.Min(one.Length, other.Length) >= 30 && (one.StartsWith(other, StringComparison.OrdinalIgnoreCase) || other.StartsWith(one, StringComparison.OrdinalIgnoreCase)));

    private async Task ChooseCameraAsync()
    {
        if (Camera is not { } camera)
            return;
        Settings.Camera = camera.Id;
        SetStage(Stage.Opening, "Opening the camera…");
        await _recorder.CloseAsync();
        var modes = await _devices.ModesAsync(camera);
        if (_isClosing || Camera != camera)
            return;
        _isFilling = true;
        _modes.Items.Clear();
        foreach (var mode in modes) _modes.Items.Add(new ComboBoxItem { Content = mode.Label, Tag = mode });
        if (modes.Count == 0) _modes.Items.Add(new ComboBoxItem { Content = "Default" });
        _modes.SelectedIndex = Math.Max(0, modes.ToList().IndexOf(DirectShowDevices.BestMode(modes)!));
        _isFilling = false;
        await OpenAsync();
    }

    private async Task OpenAsync()
    {
        if (Camera is not { } camera || _isClosing)
            return;
        SetStage(Stage.Opening, "Opening the camera…");
        try
        {
            await _recorder.OpenAsync(_devices.Input(camera, Mode, Sound));
        }
        catch (Exception ex) when (ex is FFmpegException or System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            SetStage(Stage.Nothing, ex.Message);
        }
    }

    private async Task StopByItselfAsync(string reason)
    {
        if (_isClosing)
            return;
        // What had been recorded until then is kept.
        if (_stage is Stage.Counting or Stage.Recording) await StopAsync(reopens: false);
        else await _recorder.CloseAsync();
        SetStage(Stage.Nothing, $"Camera stopped. {reason}");
    }

    private void ShowPicture()
    {
        _isShowing = false;
        if (!_recorder.TakePicture(p => _picture.WritePixels(new Int32Rect(0, 0, CameraRecorder.PreviewWidth, CameraRecorder.PreviewHeight), p, CameraRecorder.PreviewWidth * 4, 0)))
            return;
        if (_stage == Stage.Opening) SetStage(Stage.Ready);
        if (_recorder.Seconds is not { } seconds)
            return;
        if (seconds < 0 && _stage == Stage.Counting)
        {
            _count.Text = Math.Ceiling(-seconds).ToString("0");
        }
        else if (seconds >= 0)
        {
            if (_stage == Stage.Counting)
            {
                SetStage(Stage.Recording);
                _prompter.GoToStart();
                _prompter.IsRunning = _promptArea.IsVisible;
            }
            _clock.Text = TimeCode.FormatShort(seconds);
        }
    }

    // ── Recording ───────────────────────────────────────────────────────────

    private async Task ToggleAsync()
    {
        if (_stage == Stage.Ready) await StartAsync();
        else if (_stage is Stage.Counting or Stage.Recording) await StopAsync(reopens: true);
    }

    private async Task StartAsync()
    {
        if (Camera is not { } camera)
            return;
        try
        {
            var folder = AppPaths.RecordingsFor(_session.FilePath);
            if (FreeSpace(folder) < 1.5e9 && Dialogs.Ask(this, "Low disk space", "One minute takes about 120 MB.", IconKind.Warning, "Record anyway", "Cancel") != 0)
                return;
            SetStage(Stage.Counting);
            _count.Text = "";
            var encoder = await EncoderCatalog.BestAsync("h264");
            var part = Part;
            var name = MainWindow.SafeName(part is { Title.Length: > 0 } ? part.Title : "Camera");
            await _recorder.RecordAsync(_devices.Input(camera, Mode, Sound), Free(folder, name), encoder, Mode, Settings.CountdownSeconds);
        }
        catch (Exception ex) when (ex is FFmpegException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStage(Stage.Nothing, ex.Message);
        }
    }

    private static double FreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder))!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Network folders don't say.
            return double.MaxValue;
        }
    }

    private static string Free(string folder, string name)
    {
        for (int i = 1; ; i++)
        {
            var file = System.IO.Path.Combine(folder, $"{name}, take {i}");
            if (!File.Exists(file + ".mp4") && !File.Exists(file + ".mkv")) return file + ".mkv";
        }
    }

    private async Task StopAsync(bool reopens)
    {
        bool wasRecording = _stage == Stage.Recording;
        _prompter.IsRunning = false;
        SetStage(Stage.Saving);
        var file = await _recorder.CloseAsync();
        if (file is not null && wasRecording) await AddTakeAsync(file);
        else if (file is not null) File.Delete(file);
        if (reopens && !_isClosing) await OpenAsync();
    }

    private async Task AddTakeAsync(string file)
    {
        try
        {
            var info = await MediaProbe.ProbeAsync(file);
            var picture = await Task.Run(() =>
            {
                using var frame = ClipPictures.Read(file, info, Math.Min(1, info.Duration / 2), 240);
                return frame is null ? null : ThumbnailService.ToBitmap(frame);
            });
            _takes.Insert(0, new Take(file, info, picture));
        }
        catch (Exception ex) when (ex is FFmpegException or IOException or NotSupportedException or InvalidOperationException)
        {
            Log.Error("Reading a recording", ex);
            _session.Notify($"Can't read {file}: {ex.Message}", NoticeKind.Error);
        }
        ShowTakes();
    }

    private void ShowTakes()
    {
        _takeList.Children.Clear();
        if (_takes.Count == 0) _takeList.Children.Add(Ui.Text("Tick the takes to import", "Small", wraps: true));
        foreach (var take in _takes)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(take.File);
            var picture = new Border { Width = 78, Height = 44, Background = Brushes.Black, CornerRadius = new CornerRadius(3), Child = new Image { Source = take.Picture }, Cursor = Cursors.Hand, ToolTip = "Play" };
            picture.MouseLeftButtonUp += (_, _) => Watch(take);
            var tick = Ui.Check("", take.IsWanted, v =>
            {
                take.IsWanted = v;
                ShowSummary();
            }, "Import");
            System.Windows.Automation.AutomationProperties.SetName(tick, name);
            tick.VerticalAlignment = VerticalAlignment.Center;
            var words = Ui.Column(1, Ui.Text(name).With(t => (t.TextTrimming, t.ToolTip) = (TextTrimming.CharacterEllipsis, name)), Ui.Text($"{TimeCode.FormatShort(take.Info.Duration)}  ·  {take.Info.Width} × {take.Info.Height}", "Small"));
            words.VerticalAlignment = VerticalAlignment.Center;
            _takeList.Children.Add(Ui.Columns("Auto,Auto,*,Auto", tick, picture, words.Margin(9, 0, 4, 0), Ui.Button(null, () => Delete(take), IconKind.Trash, "SmallTool", "Delete")).Margin(0, 0, 0, 8));
        }
        ShowSummary();
    }

    private void ShowSummary()
    {
        int wanted = _takes.Count(t => t.IsWanted);
        _done.Content = wanted == 0 ? "Close" : wanted == 1 ? "Import" : $"Import {wanted}";
        _summary.Text = "Saved next to the project";
    }

    private void Watch(Take take)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(take.File) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Dialogs.Tell(this, "Can't open it", ex.Message, IconKind.Warning);
        }
    }

    private void Delete(Take take)
    {
        if (Dialogs.Ask(this, "Delete this take?", $"“{System.IO.Path.GetFileName(take.File)}” will be deleted from the disk.", IconKind.Trash, "Delete", "Keep") != 0)
            return;
        try
        {
            File.Delete(take.File);
            _takes.Remove(take);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Tell(this, "Can't delete it", ex.Message, IconKind.Warning);
        }
        ShowTakes();
    }

    // ── The text ────────────────────────────────────────────────────────────

    private RundownSegment? Part => (_texts.SelectedItem as ComboBoxItem)?.Tag as RundownSegment;

    private void ListTexts()
    {
        _isFilling = true;
        _texts.Items.Add(new ComboBoxItem { Content = "None" });
        foreach (var part in _session.Project.Rundown.Where(p => p.Script.Trim().Length > 0 && p.IsRead))
            _texts.Items.Add(new ComboBoxItem { Content = part.Title.Length > 0 ? part.Title : RundownNames.NameOf(part.Kind), Tag = part });
        var items = _texts.Items.Cast<ComboBoxItem>().ToList();
        // A camera is usually for a stand-up.
        _texts.SelectedItem = items.FirstOrDefault(i => i.Tag is RundownSegment { Kind: SegmentKind.StandUp, Status: SegmentStatus.ToDo }) ?? items.FirstOrDefault(i => i.Tag is RundownSegment { Kind: SegmentKind.StandUp }) ?? items[0];
        _isFilling = false;
        ShowText();
    }

    private void ShowText()
    {
        _promptArea.Visibility = Part is null ? Visibility.Collapsed : Visibility.Visible;
        _prompter.SetText(Part is { } part ? new[] { new PrompterPart(part, "", part.Script.Trim(), Palette.AccentLight) } : Array.Empty<PrompterPart>());
        PlacePrompter();
    }

    private void PlacePrompter()
    {
        if (_frame.ActualHeight < 10)
            return;
        double width = Math.Min(_frame.ActualWidth, _frame.ActualHeight * 16 / 9);
        _promptArea.Height = Math.Round(_frame.ActualHeight * 0.34);
        _prompter.TextSize = Math.Clamp(width / 27, 16, 46);
    }

    // ── The window ──────────────────────────────────────────────────────────

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Space && Keyboard.FocusedElement is not (ComboBox or ComboBoxItem or CheckBox))
        {
            e.Handled = true;
            _ = ToggleAsync();
        }
        else if (e.Key == Key.Escape && _stage is Stage.Counting or Stage.Recording)
        {
            // Not enough to close the window and lose a take.
            e.Handled = true;
            if (_stage == Stage.Counting) _ = StopAsync(reopens: true);
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_mayClose || e.Cancel)
            return;
        // The camera is let go first and, if it was recording, the take is saved.
        e.Cancel = true;
        if (_isClosing)
            return;
        _isClosing = true;
        _ = LeaveAsync();
    }

    private async Task LeaveAsync()
    {
        try
        {
            if (_stage is Stage.Counting or Stage.Recording) await StopAsync(reopens: false);
            else await _recorder.CloseAsync();
        }
        finally
        {
            Recordings.AddRange(_takes.Where(t => t.IsWanted).Reverse().Select(t => t.File));
            _mayClose = true;
            Close();
        }
    }
}
